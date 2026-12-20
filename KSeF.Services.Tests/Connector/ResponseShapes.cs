using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KSeF.Services.Tests.Connector
{
	//Zapisuje budowę odpowiedzi KSeF.Services: nazwy pól, ich typy i formaty (np. dat), bez danych.
	//Powstaje jeden plik dla każdej sprawdzanej wersji programu. Porównanie dwóch takich plików 
	//(np. .NET 9.0 i .NET Framework) pokazuje różnice, których nie wykryły same testy.
	internal static partial class ResponseShapes
	{
		private static readonly ConcurrentDictionary<string, byte> _lines = new();

		static ResponseShapes() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Save();

		public static void Add(string request, JsonNode result)
		{
			//Pomijam parametry url i numery referencyjne, aby te same żądania miały zawsze tę samą nazwę
			Add($"{request.Split('?')[0]}: ", "", result);
		}

		private static void Add(string request, string path, JsonNode? node)
		{
			switch (node)
			{
				case JsonObject obj:
					foreach (var (key, value) in obj)
					{	//Komunikaty o błędach zależą od wersji .NET, więc odnotowuję tylko ich typy i kody
						if (key is "internalType" or "hResult") _lines[$"{request}{path}.{key} = {value}"] = 0;
						else Add(request, $"{path}.{key}", value);
					}
					break;
				case JsonArray array:
					foreach (var item in array) Add(request, path + "[]", item);
					break;
				default:
					_lines[$"{request}{path} : {Describe(node)}"] = 0;
					break;
			}
		}

		private static string Describe(JsonNode? value)
		{
			if (value == null) return "null";
			if (value.GetValueKind() != JsonValueKind.String) return value.GetValueKind() is JsonValueKind.Number ? "number" : "bool";
			var text = value.GetValue<string>();
			//Liczba cyfr ułamka sekundy zależy od danych (końcowe zera są pomijane), więc jej nie odnotowuję:
			return DatePattern().IsMatch(text) ? Fraction().Replace(Digits().Replace(text, "9"), ".9") : "string";
		}

		private static void Save()
		{
			if (_lines.IsEmpty) return;
			var version = FileVersionInfo.GetVersionInfo(Path.Combine(TestSettings.ServicesFolder, "KSeF.Services.exe")).ProductVersion;
			var name = $"{version?.Split('+')[0]} {Path.GetFileName(TestSettings.ServicesFolder)}.txt";
			Directory.CreateDirectory(ConnectorSettings.ShapesFolder);
			File.WriteAllLines(Path.Combine(ConnectorSettings.ShapesFolder, name), _lines.Keys.Order(StringComparer.Ordinal));
		}

		[GeneratedRegex(@"^\d{4}-\d\d-\d\d([T ][\d:.]+(Z|[+-]\d\d:\d\d)?)?$")]
		private static partial Regex DatePattern();

		[GeneratedRegex(@"\.9+")]
		private static partial Regex Fraction();

		[GeneratedRegex(@"\d")]
		private static partial Regex Digits();
	}
}
