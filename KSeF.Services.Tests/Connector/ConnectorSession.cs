using System.Diagnostics;
using System.Text.Json.Nodes;

namespace KSeF.Services.Tests.Connector
{
	//Pojedynczy przebieg Connectora: uruchomiony KSeF.Services i stan użytkownika (zaszyfrowane tokeny, certyfikaty).
	//Metody odpowiadają funkcjom z modułów VBA: KSeF, State i Utils_ForKSeF.
	public sealed class ConnectorSession : IDisposable
	{
		private const int AUTH_SUCCESS = 200;
		private static readonly TimeSpan AUTH_TIMEOUT = TimeSpan.FromSeconds(120); //KsefServices:Timeout:Authorization
		private static readonly TimeSpan POLLING = TimeSpan.FromSeconds(1);	//DelayAfter:* w Connector.xml
		private static readonly TimeSpan MIN_VALIDITY = TimeSpan.FromSeconds(5);
		private static readonly TimeSpan MAX_RETRY = TimeSpan.FromMinutes(2); //Connector czekałby tyle, ile zażąda KSeF

		private JsonObject? _tokens; //rezultat GetAccessTokens

		public ConnectorClient Client { get; }
		public List<string> Requests { get; } = []; //nazwy wysłanych żądań

		public ConnectorSession(bool offline = false) { Client = ConnectorClient.Start(offline); }

		public void Dispose() => Client.Dispose();

		//Wysyła żądanie, a gdy KSeF zgłosi błąd 429 - odczekuje i ponawia je (por. KSeF.CallRequest)
		public JsonNode Invoke(string request, JsonObject? arguments = null, bool addToken = false)
		{
			while (true)
			{
				if (addToken) (arguments ??= [])["accessToken"] = GetAccessToken();
				try
				{
					Requests.Add(request.Split('?')[0]);
					return Client.Send(request, arguments);
				}
				catch (ConnectorException ex) when (ex.RetryAfterSeconds != null && ex.RetryAfterSeconds <= MAX_RETRY.TotalSeconds)
				{
					Thread.Sleep(TimeSpan.FromSeconds(ex.RetryAfterSeconds.Value));
				}
			}
		}

		//Wywołuje dowolny endpoint API żądaniem ogólnym (por. KSeF.Rest)
		public JsonNode Rest(string endpoint, JsonNode body) => Invoke("/api/v2/" + endpoint,
				new() { ["method"] = "POST", ["body"] = ConnectorJson.SerializeBody(body) }, addToken: true);

		//Powtarza żądanie co sekundę, dopóki status jest mniejszy od 200
		public JsonNode WaitFor(string request, Func<JsonObject> arguments, TimeSpan timeout)
		{
			var watch = Stopwatch.StartNew();
			while (true)
			{
				Thread.Sleep(POLLING);
				var result = Invoke(request, arguments(), addToken: true);
				if (result["status"]!["code"]!.GetValue<int>() >= 200) return result;
				if (watch.Elapsed > timeout) throw new TimeoutException($"{request}: status {result["status"]} after {timeout}");
			}
		}

		//------------------ Tokeny i certyfikaty ---------------------

		//Zwraca token dostępowy: zapisany, odświeżony, albo uzyskany certyfikatem (por. KSeF.GetAccessToken)
		public string GetAccessToken()
		{
			_tokens ??= LoadTokens();
			if (_tokens != null)
			{
				if (IsValid(_tokens["accessToken"])) return TokenOf(_tokens["accessToken"]);
				if (IsValid(_tokens["refreshToken"]))
				{
					var result = Invoke("RefreshAccessToken", new() { ["refreshToken"] = TokenOf(_tokens["refreshToken"]) });
					_tokens["accessToken"] = result["accessToken"]!.DeepClone();
					SaveTokens(_tokens);
					return TokenOf(_tokens["accessToken"]);
				}
			}
			Authenticate();
			return TokenOf(_tokens!["accessToken"]);
		}

		private void Authenticate()
		{
			var certificatePem = GetCertificate();
			var challenge = Invoke("GetAuthChallenge")["challenge"]!.GetValue<string>();
			var operation = Invoke("SubmitXadesAuthRequest",
								new() { ["challenge"] = challenge, ["nip"] = TestSettings.NIP, ["certificatePem"] = certificatePem });
			var authToken = TokenOf(operation["authenticationToken"]);
			var referenceNumber = operation["referenceNumber"]!.GetValue<string>();

			var watch = Stopwatch.StartNew();
			JsonNode status;
			do
			{
				Thread.Sleep(POLLING);
				status = Invoke("GetAuthStatus", new() { ["referenceNumber"] = referenceNumber, ["authToken"] = authToken })["status"]!;
			} while (status["code"]!.GetValue<int>() < AUTH_SUCCESS && watch.Elapsed < AUTH_TIMEOUT);
			if (status["code"]!.GetValue<int>() != AUTH_SUCCESS) throw new InvalidOperationException($"Authentication failed: {status}");

			_tokens = Invoke("GetAccessTokens", new() { ["authToken"] = authToken }).AsObject();
			SaveTokens(_tokens);
		}

		//Zwraca pieczęć testową (PEM). Connector przechowuje osobno certyfikat i klucz, a przed użyciem łączy je znakiem LF.
		//Argumenty:
		//	offline:	True: certyfikat do podpisywania faktur offline (klucz ECDsa), False: do uwierzytelnienia (RSA)
		public string GetCertificate(bool offline = false)
		{
			const string END_MARK = "-----END CERTIFICATE-----";
			var path = Path.Combine(ConnectorSettings.DataFolder, offline ? "seal-offline.pem" : "seal.pem");
			if (!File.Exists(path) || File.GetCreationTime(path) < DateTime.Now.AddMonths(-11))
			{
				File.Delete(path);
				Invoke("#CreateTestSeal", new()
				{
					["nip"] = TestSettings.NIP,
					["formalName"] = "Zażółć Testy Connectora",
					["commonName"] = "KSeF.Services.Tests",
					["encryption"] = offline ? "ECDsa" : "Rsa",
					["validFrom"] = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"),
					["validTo"] = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
					["saveTo"] = path
				});
			}
			var text = File.ReadAllText(path);
			var position = text.IndexOf(END_MARK) + END_MARK.Length;
			return text[..position].Trim() + "\n" + text[position..].Trim();
		}

		//Zmienia zapisany stan tak, jakby token dostępowy stracił ważność
		public void ExpireAccessToken()
		{
			var tokens = LoadTokens()!;
			tokens["accessToken"]!["validUntil"] = ConnectorSettings.ToApiTime(DateTimeOffset.Now.AddMinutes(-1));
			SaveTokens(tokens);
			_tokens = null;
		}

		private JsonObject? LoadTokens() => File.Exists(ConnectorSettings.StateFile) ?
					JsonNode.Parse(Decrypt(File.ReadAllText(ConnectorSettings.StateFile)))!.AsObject() : null;

		private void SaveTokens(JsonObject tokens) => File.WriteAllText(ConnectorSettings.StateFile, Encrypt(ConnectorJson.Serialize(tokens)));

		private static string TokenOf(JsonNode? token) => token!["token"]!.GetValue<string>();

		private static bool IsValid(JsonNode? token) => token != null &&
					DateTimeOffset.Parse(token["validUntil"]!.GetValue<string>()) > DateTimeOffset.Now + MIN_VALIDITY;

		//------------------ Polecenia lokalne ---------------------

		public string ToBase64(string text) => Invoke("#ToBase64", new() { ["text"] = text })["base64"]!.GetValue<string>();

		public string FromBase64(string base64) => Invoke("#FromBase64", new() { ["base64"] = base64 })["text"]!.GetValue<string>();

		//Szyfruje tekst (DAPI, a gdy jest podane hasło - AES). Dodatkowy kod maskujący to nazwa użytkownika Windows
		public string Encrypt(string text, string? pwd = null)
		{
			var arguments = new JsonObject() { ["mix"] = ToBase64(Environment.UserName), ["plainBase64"] = ToBase64(text) };
			if (pwd != null) arguments["pwd"] = pwd;
			return Invoke("#EncodeData", arguments)["encryptedBase64"]!.GetValue<string>();
		}

		public string Decrypt(string encryptedBase64, string? pwd = null)
		{
			var arguments = new JsonObject() { ["mix"] = ToBase64(Environment.UserName), ["encryptedBase64"] = encryptedBase64 };
			if (pwd != null) arguments["pwd"] = pwd;
			return FromBase64(Invoke("#DecodeData", arguments)["plainBase64"]!.GetValue<string>());
		}
	}
}
