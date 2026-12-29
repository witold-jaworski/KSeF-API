using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace KSeF.Services.Tests
{
	//Wspólny dla wszystkich testów online: uruchomiony KSeF.Services, połączony ze środowiskiem TEST,
	//oraz dane uwierzytelniające (certyfikat i tokeny). Tworzony raz na całe uruchomienie testów.
	public sealed class KsefSession : IAsyncLifetime
	{
		private record StoredToken(string Token, DateTimeOffset ValidUntil); //zawartość pliku refreshToken.json

		private const int AUTH_IN_PROGRESS = 100;
		private const int AUTH_SUCCESS = 200;
		private static readonly TimeSpan AUTH_TIMEOUT = TimeSpan.FromSeconds(60);
		private static readonly TimeSpan MARGIN = TimeSpan.FromMinutes(5); //zapas, aby token lub certyfikat nie wygasł w trakcie testów

		private ServicesClient? _client;
		private StoredToken? _accessToken;

		public ServicesClient Client => _client ?? throw new InvalidOperationException("KSeF.Services is not running");

		public async Task InitializeAsync() => _client = await ServicesClient.StartAsync(TestSettings.TARGET);

		public async Task DisposeAsync() { if (_client != null) await _client.DisposeAsync(); }

		//Zwraca ważny token dostępowy. Używaj tej metody w testach, które go wymagają.
		//Korzysta z zapisanego refresh tokena, a uwierzytelnia się od nowa tylko wtedy, gdy go nie ma lub wygasł.
		public async Task<string> GetAccessTokenAsync()
		{
			if (!IsValid(_accessToken))
			{
				var refreshToken = LoadRefreshToken();
				if (!IsValid(refreshToken))
				{
					await AuthenticateAsync();
					refreshToken = LoadRefreshToken();
				}
				var result = await Client.SendAsync("RefreshAccessToken", new { refreshToken = refreshToken!.Token });
				_accessToken = ReadToken(result, "accessToken");
			}
			return _accessToken!.Token;
		}

		//Uwierzytelnia się certyfikatem (pieczęcią testową) i zapisuje otrzymany refresh token do pliku.
		//Zwraca rezultat GetAccessTokens
		public async Task<JsonElement> AuthenticateAsync()
		{
			var tokens = await AuthenticateAsync(TestSettings.NIP, await GetSealAsync());
			File.WriteAllText(TestSettings.RefreshTokenFile, JsonSerializer.Serialize(ReadToken(tokens, "refreshToken")));
			_accessToken = null; //niech kolejne testy skorzystają już z nowego refresh tokena
			return tokens;
		}

		//Uwierzytelnia się podanym certyfikatem (PEM z kluczem prywatnym) w kontekście podanego NIP. Niczego nie zapisuje.
		//Zwraca rezultat GetAccessTokens
		public async Task<JsonElement> AuthenticateAsync(string nip, string certificatePem)
		{
			var challenge = await Client.SendAsync("GetAuthChallenge");
			var operation = await Client.SendAsync("SubmitXadesAuthRequest", new
			{
				challenge = challenge.GetProperty("challenge").GetString(),
				nip,
				certificatePem
			});
			var authToken = operation.GetProperty("authenticationToken").GetProperty("token").GetString();

			await WaitForAuthenticationAsync(operation.GetProperty("referenceNumber").GetString(), authToken);

			return await Client.SendAsync("GetAccessTokens", new { authToken });
		}

		//Czeka na zakończenie procesu uwierzytelnienia
		private async Task WaitForAuthenticationAsync(string? referenceNumber, string? authToken)
		{
			var deadline = DateTime.UtcNow + AUTH_TIMEOUT;
			while (true)
			{
				var status = (await Client.SendAsync("GetAuthStatus", new { referenceNumber, authToken })).GetProperty("status");
				var code = status.GetProperty("code").GetInt32();
				if (code == AUTH_SUCCESS) return;
				if (code != AUTH_IN_PROGRESS) throw new InvalidOperationException($"Authentication failed: {status}");
				if (DateTime.UtcNow > deadline) throw new TimeoutException($"Authentication not completed in {AUTH_TIMEOUT}: {status}");
				await Task.Delay(1000);
			}
		}

		//Zwraca pieczęć testową (PEM z kluczem prywatnym). Tworzy ją, gdy jeszcze nie istnieje lub wygasła.
		private async Task<string> GetSealAsync()
		{
			if (File.Exists(TestSettings.SealFile))
			{
				using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(TestSettings.SealFile));
				if (certificate.NotAfter > DateTime.Now + MARGIN) return File.ReadAllText(TestSettings.SealFile);
			}
			await Client.SendAsync("#CreateTestSeal", new
			{
				formalName = "KSeF.Services.Tests",
				nip = TestSettings.NIP,
				validFrom = DateTime.Today.AddDays(-1), //dzień wcześniej - na wypadek różnicy zegarów
				validTo = DateTime.Today.AddYears(1),
				saveTo = TestSettings.SealFile
			});
			return File.ReadAllText(TestSettings.SealFile);
		}

		private static StoredToken? LoadRefreshToken() => File.Exists(TestSettings.RefreshTokenFile)
			? JsonSerializer.Deserialize<StoredToken>(File.ReadAllText(TestSettings.RefreshTokenFile)) : null;

		private static StoredToken ReadToken(JsonElement result, string field)
		{
			var token = result.GetProperty(field);
			return new(token.GetProperty("token").GetString()!, token.GetProperty("validUntil").GetDateTimeOffset());
		}

		private static bool IsValid(StoredToken? token) => token != null && token.ValidUntil > DateTimeOffset.Now + MARGIN;
	}

	//Klasy testów online oznaczaj atrybutem [Collection(KsefCollection.NAME)]: 
	//współdzielą wtedy jedną instancję KsefSession i nie są wykonywane równolegle.
	[CollectionDefinition(NAME)]
	public class KsefCollection : ICollectionFixture<KsefSession>
	{
		public const string NAME = "KSeF TEST";
	}
}
