using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using KSeF.Client.Core.Exceptions;

//Moduł na różne statyczne klasy z metodami rozszerzającymi funkcjonalność klas standardowych 
namespace KSeF.Services
{
	public enum PemSection
	{
		CERTIFICATE,
		PRIVATE_KEY,
		PUBLIC_KEY
	}

	//Drobne rozszerzenie, zamieniające podkreślenia w wyliczeniu PemSection na spacje:
	public static class PemSectionNames
	{
		public static string AsString(this PemSection section)
		{ return section.ToString().Replace('_', ' '); }
	}

	//Metody podmieniające znaki końca linii w tekstach.
	//Stworzone z myśla o komunikacji poprzez potoki nazwane - tam jedyną jednostką odczytu jest "linia"
	//więc trzeba w tekście wejścowym podmienić znaki \cr i \n na jakieś inne, a przy wczytywaniu - zamienić je z powrotem w \r  i \n
	public static class StringExtensions
	{
		private static int xCR = -1; //-1 oznacza: nie zainicjalizowany
		private static int xLF = -1; //(co prawda w konfiguracji programu powinno wszystko być na miejscu, ale gdy ktoś to błędnie wywoła...)

		//Inicjalizuje klasę przy pierwszym użyciu odpowiedniej metody:
		private static bool IsInitialized()
		{
			if (xCR == 0 || xLF == 0) return false;	//Inicjalizacja się nie udała
			if (xLF < 0 || xCR < 0) //Wołany po raz pierwszy: spróbuj zainicjalizować:
			{
				xCR = Program.Config.GetValue<int>("EOLReplacements:CR"); //Jeżeli nie ustawiono jeszcze konfiguracji - ta linia spowoduje wyjątek
				xLF = Program.Config.GetValue<int>("EOLReplacements:LF");
			}
			return true;
		}

		//Zastępuje w otrzymanym tekście znaki \r i \n "umówionymi z Klientem" zamiennikami, i zapisuje jako (technicznie) pojedynczą linię
		public static string? AsSingleLine(this string? multiline)
		{
			if (!IsInitialized()) return null;
			if (multiline == null) return null; 
			return multiline.Replace('\n', (char)xLF).Replace('\r', (char)xCR);
		}

		//Zastępuje w tekście "umówione z Klientem" zamienniki znakami \r i \n , 
		public static string? AsMultiLine(this string? encoded)
		{
			if (!IsInitialized()) return null;
			if(encoded == null) return null;	
			return encoded.Replace((char)xLF, '\n').Replace((char)xCR, '\r');
		}


		//Specyficznych wyszukiwań nigdy za wiele:
		//Znajdowanie początku sekcji w pliku PEM
		//Argumenty:
		//	pem:		preszukiwany tekst w formacie PEM
		//	section:	sekcja PEM ("PRIVATE KEY", "PUBLIC KEY", "CERTIFICATE")
		private static int BeginPemSection(this string pem, string section)
		{
			var pos = pem.IndexOf(section);
			if (pos < 0) return -1;
			pos = pem.LastIndexOf('\n', pos); //Pierwszy znak nowej linii poprzedzający <section>
			if (pos < 0) return 0;
			else return pos + 1;
		}
		//Znajdowanie końca sekcji w pliku PEM
		//Argumenty:
		//	pem:		preszukiwany tekst w formacie PEM
		//	section:	sekcja PEM ("PRIVATE KEY", "PUBLIC KEY", "CERTIFICATE")
		private static int EndPemSection(this string pem, string section)
		{
			var pos = pem.LastIndexOf(section, pem.Length-1);
			if (pos < 0) return -1;
			pos = pem.IndexOf('\n', pos); //Pierwszy znak nowej linii poprzedzający <section>
			if (pos < 0) return pem.Length -1;
			else return pos;
		}
		//Zwraca zawartość wybranej sekcji z pełnego tekstu zawartości pliku *.pem (może się składać z kilku części)
		//Argumenty:
		//	section:	wybór poszukowanej sekcji. Gdy wybierzesz PRIVATE_KEY,
		//				zwróci każdy napotkany rodzaj: --RSA PRIVATE KEY--, --EC PRIVATE KEY--, itd
		//  asBase64:	opcjonalny. Zwróci samą zawartość, bez dekoratorów i znaków nowej linii
		public static string? GetPemSection(this string? pem, PemSection section, bool asBase64 = false)
		{
			if (pem == null) return null;
			var label = section.AsString();
			var begin = BeginPemSection(pem, label);
			if(begin < 0) return null; //nie ma takiej sekcji
			var end = EndPemSection(pem, label);
			Debug.Assert(end > begin);
			if (asBase64)
			{
				begin = pem.IndexOf('\n', begin);
				end = pem.LastIndexOf('\n', end - 1);
				Debug.Assert(begin > 0); Debug.Assert(end > begin);
				pem = pem.Substring(begin+1, end - begin-1);
				return pem.Replace("\r", "").Replace("\n", "");
			}
			else
			{
				return pem.Substring(begin, end - begin + 1).Replace("\r", ""); //Na wszelki wypadek: usuń wszystkie CR, znaki nowej linii to tylko LF
			}
		}
	}

	public static class DateTimeExtensions
	{
		//Zwraca timestamp (UTC), w znormalizowanym formacie tekstowym
		public static string GetTimestamp(this DateTime dateTime)
		{
			return dateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
		}
	}

	//Serializacja wyjątków do Json
	public static class JsonExtensions
	{
		//Pomocnicza klasa - skrót do Dictionary<string, object?>, dodana wyłącznie dla większej czytelności poniższego kodu
		private class JsonBag : Dictionary<string, object?> { }		
		private static JsonBag ExceptionForJsonBuilder(Exception ex, int level = 0)
		{
			Debug.Assert(ex != null);
			var exception = new JsonBag()
			{
				{"internalType", ex.GetType().ToString()},
				{"hResult", ex.HResult.ToString("x8")},
				{"exceptionDescription", ex.Message },
				{"exceptionSource", ex.Source??"" },
				{"exceptionTarget", ex.TargetSite?.ToString()??""}
			};

			if (ex is KsefRateLimitException)
			{
				KsefRateLimitException? rex=ex as KsefRateLimitException;
				Debug.Assert(rex != null);
				exception.Add("recommendedDelay", rex.RecommendedDelay);
				if (rex.RetryAfterDate != null) exception.Add("retryAfterDate", rex.RetryAfterDate);
				if (rex.RetryAfterSeconds != null) exception.Add("retryAfterSeconds", rex.RetryAfterSeconds);
			}

			if (ex.InnerException != null) 
					exception.Add("triggeredBy", ExceptionForJsonBuilder(ex.InnerException, level + 1));
			return exception;
		}

		//Metoda tworzy "ładniejszą" serializację od standardowej:
		//Argumenty:
		//	programState: status programu w chwili wstąpienia błędu
		public static string ToJson(this Exception ex, string? programState = "")
		{
			var exception = ExceptionForJsonBuilder(ex);

			var envelope = new JsonBag()
			{
				{"exception", exception},
				{"applicationState", programState??""},
				{"timestamp", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ") }
			};

			string result = JsonSerializer.Serialize(envelope);
			return result.Replace(@"\u0027","'"); //TODO: na razie brutalnie przywracam "escapowane" apostrofy
		}

		//------ poniższe dwie funkcje są wykorzystywane w namespace Ksef.Services.Test (przez PostHandler) oraz Ksef.Services.Api (DefaultHandler) -------

		/* Poprzednia wersja konwertera (z Ksef.Services 1.03):
		//Pomocnicze: parser danych wejściowych
		//Argumenty: 
		//	json: dane wejściowe
		public static object Parse(string json)
		{
			if (json.StartsWith('[')) return ParseList(json);
			else return ParseDictionary(json); 
		}

		//Pomocnicze: parser danych wejściowych
		//Argumenty: 
		//	json: dane wejściowe (zaczynające się od "{")
		private static ExpandoObject ParseDictionary(string json)
		{
			dynamic? input = JsonSerializer.Deserialize<ExpandoObject>(json);
			if (input == null) throw new ArgumentNullException($"Failed to parse received data:\n\t'{json}'");
			//Spróbuj rozwinąć ewentualne struktury wewnętrzne (umieszczam je jako stringi, z apostrofami zamiast cudzysłowów):
			IDictionary<string, object?> inp = input;
			string[] keys = inp.Keys.ToArray();
			foreach (var key in keys)
			{  //Json w .NET konwertuje zagnieżdżone słowniki w danych wejściowych jako pojedynczy JsonElement
			   //więc przesyłam je jako tekst w którym cudzysłowy są zastąpione spacjami.
			   //(to niestety trzeba powtarzać dla każdego zagnieżdżenia przesyłanej struktury) 
				if (inp[key] == null) continue;
				var elm = inp[key]; //Każdy element w tym słowniku to JsonElement
				if (elm == null) continue;
				var value = elm.ToString() ?? ""; //pomocnicza zmienna, by nie wydłużać warunku w if():
				if (value.StartsWith('[') || value.StartsWith('{'))
					inp[key] = Parse(value.Replace('\'', '"'));
			}
			return input;
		}
		//Pomocnicze: parser danych wejściowych
		//Argumenty: 
		//	json: dane wejściowe (zaczynające się od "[")
		private static List<object> ParseList(string json)
		{
			var input = JsonSerializer.Deserialize<List<ExpandoObject>>(json);
			List<object> result = [];
			if (input == null) throw new ArgumentNullException($"Failed to parse received data:\n\t'{json}'");
			//Spróbuj rozwinąć ewentualne struktury wewnętrzne (umieszczam je jako stringi, z apostrofami zamiast cudzysłowów):
			for (int i = 0; i < input.Count; i++)
			{   
				var elm = input[i]; //Każdy element w tym słowniku to JsonElement
				if (elm == null) continue;
				var value = elm.ToString() ?? ""; //pomocnicza zmienna, by nie wydłużać warunku w if():
				if (value.StartsWith('[') || value.StartsWith('{'))
					result.Add(Parse(value.Replace('\'', '"')));
				else result.Add(elm);
			}
			return result;
		}
		*/

		// Parser danych z formatu JSON, ale z apostrofami jako ogranicznikami stringów 
		// ('' wewnątrz stringu = pojedynczy apostrof, jak w VBA).
		// Sekwencje z \ oznaczają to samo co w JSON (np. \n, \/, \u0142), a \' to cudzysłów (bo apostrof zastępuje cudzysłów).
		// Wynik: List<object?> dla list, ExpandoObject dla obiektów (słowników),
		// wartości proste jako string / int / long / double / bool / null.
		//dane wejściowe opisujące listę lub obiekt
		//Argumenty:
		//	input: tekst opisujący listę lub obiekt (zaczynający się od "[" lub "{")
		//Zwraca: List<object?> albo ExpandoObject
		//Opracowany przez Claude AI.
		public static object Parse(string input)
		{
			ArgumentNullException.ThrowIfNull(input);

			string json = ApostrophesToJson(input);
			JsonDocument doc;
			try { doc = JsonDocument.Parse(json); }
			catch (JsonException ex)
			{
				throw new JsonException($"Failed to parse received data: {ex.Message}", ex);
			}

			using (doc)
			{
				var root = doc.RootElement;
				if (root.ValueKind != JsonValueKind.Array && root.ValueKind != JsonValueKind.Object)
					throw new JsonException($"Expected a list or an object, got {root.ValueKind}");
				return ToDynamic(root)!;
			}
		}

		//Pomocnicze: wersje z typowanym wynikiem
		/*
		private static List<object?> ParseList(string input) =>
			Parse(input) as List<object?>
			?? throw new JsonException($"Expected a list:\n\t'{input}'");

		private static ExpandoObject ParseObject(string input) =>
			Parse(input) as ExpandoObject
			?? throw new JsonException($"Expected an object:\n\t'{input}'");
		*/

		//Konwersja JsonElement -> typy .NET przyjazne dla 'dynamic'
		private static object? ToDynamic(JsonElement elm) => elm.ValueKind switch
		{
			JsonValueKind.Object => ToExpando(elm),
			JsonValueKind.Array => elm.EnumerateArray().Select(ToDynamic).ToList(),
			JsonValueKind.String => elm.GetString(),
			JsonValueKind.Number => ToNumber(elm),
			JsonValueKind.True => true,
			JsonValueKind.False => false,
			_ => null   // Null, Undefined
		};

		//Konwersja JsonElement -> ExpandoObject
		private static ExpandoObject ToExpando(JsonElement elm)
		{
			var obj = new ExpandoObject();
			var dict = (IDictionary<string, object?>)obj;
			foreach (var prop in elm.EnumerateObject())
				dict[prop.Name] = ToDynamic(prop.Value);   // indeksator: przy duplikacie klucza wygrywa ostatni
			return obj;
		}

		//Konwersja JsonElement -> licza: liczby całkowite jako int/long, pozostałe jako double
		private static object ToNumber(JsonElement elm)
		{
			if (elm.TryGetInt32(out int i)) return i;
			if (elm.TryGetInt64(out long l)) return l;
			return elm.GetDouble();
		}


		//Zamiana "JSON-a z apostrofami" na poprawny JSON
		private static string ApostrophesToJson(string input)
		{
			var sb = new StringBuilder(input.Length + 16);
			bool inString = false;

			for (int i = 0; i < input.Length; i++)
			{
				char c = input[i];
				if (!inString)
				{
					if (c == '\'') { inString = true; sb.Append('"'); }
					else sb.Append(c);
					continue;
				}

				switch (c)
				{
					case '\'':
						if (i + 1 < input.Length && input[i + 1] == '\'' && inString)
						{ sb.Append('\''); i++; }              // '' -> '
						else
						{ inString = false; sb.Append('"'); } // koniec stringu
						break;
					case '"': sb.Append("\\\""); break;       // cudzysłów w tekście (z VBA jako zwykły znak)
					case '\\':
						int length = EscapeLength(input, i);
						if (length == 0) sb.Append("\\\\");         // zwykły znak '\' 
						else
						{
							if (input[i + 1] == '\'') sb.Append("\\\""); // \' -> \"
							else sb.Append(input, i, length);
							i += length - 1;
						}
						break;
					case '\n': sb.Append("\\n"); break;
					case '\r': sb.Append("\\r"); break;
					case '\t': sb.Append("\\t"); break;
					default:
						if (c < ' ') sb.Append($"\\u{(int)c:x4}"); // pozostałe znaki sterujące
						else sb.Append(c);
						break;
				}
			}

			if (inString)
				throw new JsonException("Unterminated string in received data");
			return sb.ToString();
		}

		//Pomocnicza: zwraca długość sekwencji JSON (\n, \/, \u0142...), albo 0, gdy to nie jest taka sekwencja (np. ścieżka D:\Dane)
		//Argumenty:
		//	input:	przeglądany tekst
		//	start:	pozycja znaku '\'
		private static int EscapeLength(string input, int start)
		{
			const int UNICODE_LENGTH = 6; //\uXXXX
			if (start + 1 >= input.Length) return 0;
			char c = input[start + 1];
			if (c == 'u')
				return start + UNICODE_LENGTH <= input.Length
					&& input.AsSpan(start + 2, UNICODE_LENGTH - 2).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0 ? UNICODE_LENGTH : 0;
			return "'\"\\/bfnrt".Contains(c) ? 2 : 0;
		}

		//------------------ koniec implementacji konwersji JSON na obiekty 
		//Pomocnicze: odczytanie wartości tekstowej ze słownika
		//Argumenty:
		//	key:		klucz słownika
		//	fallback:	[opcjonalny] wartość zwrócacana przez funkcję, gdy to pole słownika jest null
		//UWAGI: funkcja dodana, aby VS Code Analyzer "odczepił" się ze swoimi poradami (messages)
		public static string AsString(this IDictionary<string, object?> dict, string key, string fallback = "")
		{
			var tp = dict[key]; //zgłosi wyjątek, jeżeli klucz nie istnieje
			if(tp == null) return fallback;
			return tp.ToString()??fallback;
		}

		//Opcje serializacji wyników metod
		private static readonly JsonSerializerOptions _jsonOutputSettings = new()
		{
			PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
			ReadCommentHandling = JsonCommentHandling.Skip,
			AllowOutOfOrderMetadataProperties = true,
			WriteIndented = false,
			PropertyNameCaseInsensitive = true,
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
			Converters = { new JsonStringEnumConverter() }
		};

		//Serializuje klasę zgodnie z konwencją API (CamelCase)
		public static string ToJson<T>(this T data)
		{
			return JsonSerializer.Serialize(data, _jsonOutputSettings);
		}
	}

	//Pomocnicze: rozszerzenie maskujące wartości pól w raportowanych strukturach JSON, które mogą być poufne
	public static class LoggerExtensions
	{

		//Maskowanie poufnych pól w tekstach JSON (na potrzeby loga)
		private const int MASK_BORDER_LENGTH = 5;
		private const string MASK_FIELD = "(...)";
		private const string MASK_DATA = "{...}";
		private const string RESTRICTED_REQUESTS = "#EncodeData, #DecodeData, #FromBase64, #ToBase64"; //Danych tych żądań w ogóle nie pokazuj
		//Pola, których wartości ukrywamy w całości (hasła, klucze):
		private readonly static string[] _hiddenFields = ["password", "pwd", "privateKeyPem", "base64Key", "cipherKey", "authorization"];
		//Pola, w których pokazujemy tylko pierwsze i ostatnie znaki (aby w logu można było odróżnić od siebie np. kolejne tokeny):
		private readonly static string[] _maskedFields = ["token", "certificatePem", "accessToken", "refreshToken", "authToken"];
		//Odnotowuje w logu dane przekazane wraz z żądaniem (tylko gdy logLevel jest Debug lub Trace)
		//Argumenty:
		//	request:	żądanie
		//	json:		tekst otrzymanych danych (struktura JSON)
		public static void LogRequestData(this ILogger logger, string request, string? json)
		{
			if(!logger.IsEnabled(LogLevel.Debug)) return;
			if (json == null) return;
			json = json.Replace("\n", "\n\t");
			if (RESTRICTED_REQUESTS.Contains(request, StringComparison.OrdinalIgnoreCase)) 
				json = MASK_DATA;
			else
				MaskRestrictedFields(ref json);

			logger.LogDebug("Received data accompanying request '{request}':\n\n\t{data}\n", request, json);
		}

		//Odnotowuje w logu rezultat żądania (tylko gdy logLevel jest Debug lub Trace)
		//Argumenty:
		//	request:	żądanie
		//	json:		tekst zwracanych danych (struktura JSON)
		public static void LogReturnedData(this ILogger logger, string request, string? json)
		{
			if (!logger.IsEnabled(LogLevel.Debug)) return;
			if (json == null) return;
			json = json.Replace("\n", "\n\t");
			if (RESTRICTED_REQUESTS.Contains(request, StringComparison.OrdinalIgnoreCase)) 
				json = MASK_DATA;
			else
				MaskRestrictedFields(ref json);

			logger.LogDebug("Sending (processed) result to the caller:\n\n\t{result}\n", json);
		}
		//Wyrażenie wyszukujące w tekście JSON pola z list _hiddenFields i _maskedFields. Wielkość liter w nazwach pól nie ma znaczenia 
		//(bo nie ma go także przy deserializacji danych wejściowych). Grupy: 
		//	head:	nazwa pola z dwukropkiem,
		//	field:	sama nazwa pola, 
		//	open, value, close:	wartość pola i jej ograniczniki.
		//Rozpoznaje ograniczniki: ", ' (por. JsonExtensions.Parse()) i \" (JSON zagnieżdżony w innym tekście JSON).
		//Działa także dla niepoprawnego JSON: wartość bez ogranicznika końcowego jest maskowana do końca tekstu.
		//Pomija wartości null oraz zagnieżdżone obiekty i listy (ale przeszukuje ich wnętrza).
		private readonly static Regex _restrictedFieldsRegex = new(
			@"(?<head>(?<q>\\""|""|')(?<field>" + string.Join('|', _hiddenFields.Concat(_maskedFields)) + @")\k<q>\s*:\s*)" +
			@"(?:(?<open>\\"")(?<value>(?>\\\\\\""|\\\\\\\\|(?!\\"").)*)(?<close>\\""|\z)" +
			@"|(?<open>"")(?<value>(?>[^""\\]+|\\.)*)(?<close>""|\\?\z)" +
			@"|(?<open>')(?<value>(?>[^']+|'')*)(?<close>'|\z)" +
			@"|(?!null\b|[\s{\[])(?<value>[^,}\]\r\n]+))",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.Compiled);

		//Pomocnicze: maskuje w tekście zastrzeżone pola
		//Argumenty:
		//	json: tekst do ewentualnej modyfikacji.
		public static void MaskRestrictedFields(ref string json)
		{
			json = _restrictedFieldsRegex.Replace(json, MaskMatch);
		}

		//Pomocnicza: zwraca tekst, który ma zastąpić znalezione pole
		private static string MaskMatch(Match match)
		{
			string value = match.Groups["value"].Value;
			string masked = MASK_FIELD;
			bool hideAll = _hiddenFields.Contains(match.Groups["field"].Value, StringComparer.OrdinalIgnoreCase);
			if (!hideAll && value.Length > 4 * MASK_BORDER_LENGTH) //krótkich wartości nie pokazujemy nawet częściowo
				masked = value[..MASK_BORDER_LENGTH] + MASK_FIELD + value[^MASK_BORDER_LENGTH..];
			return match.Groups["head"].Value + match.Groups["open"].Value + masked + match.Groups["close"].Value;
		}

		//Konwersja nagłówków żądania HTTP na string do logwania (ukrywa dane logowania)
		//Argumenty:
		//	headers: nagłówki żądania
		public static string LogRequestHeaders(HttpRequestHeaders headers)
		{
			if (headers == null) return string.Empty;

			var sb = new StringBuilder();

			foreach (var header in headers)
			{
				// Join multiple values for the same header key with a comma
				string headerValue = string.Join(", ", header.Value);

				// Check if this is the Authorization header
				if (header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
				{
					headerValue = MaskAuthorizationToken(headerValue);
				}

				sb.AppendLine($"\t{header.Key}: {headerValue}");
			}

			return sb.ToString();
		}

		//Maskowanie nagłowka Authorization:
		//Argumenty:
		//	value:	tekst (wartość) nagłówka
		private static string MaskAuthorizationToken(string value)
		{
			const string bearerPrefix = "Bearer ";

			// Only attempt to mask if it's a Bearer token
			if (value.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase))
			{
				string token = value[bearerPrefix.Length..].Trim();

				// If the token is too short to mask effectively, hide it completely
				if (token.Length <= 10)
				{
					return $"{bearerPrefix}(...)";
				}

				string start = token[..5];
				string end = token[^5..];

				return $"{bearerPrefix}{start}(...){end}";
			}

			// If it's another type of Auth (like Basic), it's safer to mask it entirely
			return "**MASKED**";
		}
	}

}
