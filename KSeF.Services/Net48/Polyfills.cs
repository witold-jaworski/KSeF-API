//Odpowiedniki typów i metod .NET 9, których nie ma w .NET Framework 4.8. Mają te same nazwy i argumenty co oryginały,
//dzięki czemu wspólny kod programu kompiluje się w obu wariantach bez zmian.
global using Lock = System.Object;
global using KSeF.Services.Net48;
using System.Globalization;
using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace System
{
	//Data bez czasu. W JSON zapisywana tak jak w .NET 9: "rrrr-mm-dd"
	[JsonConverter(typeof(JsonConverter))]
	internal readonly struct DateOnly(DateTime date)
	{
		private readonly DateTime _date = date.Date;
		public static DateOnly FromDateTime(DateTime date) => new(date);
		public override string ToString() => _date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

		private sealed class JsonConverter : JsonConverter<DateOnly>
		{
			public override DateOnly Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
				=> new(DateTime.ParseExact(reader.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture));
			public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options)
				=> writer.WriteStringValue(value.ToString());
		}
	}
}

namespace KSeF.Services.Net48
{
	//Potok nazwany z podanymi uprawnieniami (w .NET Framework przyjmuje je zwykły konstruktor)
	internal static class NamedPipeServerStreamAcl
	{
		public static NamedPipeServerStream Create(string name, PipeDirection direction, int maxInstances, PipeTransmissionMode mode,
													PipeOptions options, int inBufferSize, int outBufferSize, PipeSecurity security)
			=> new(name, direction, maxInstances, mode, options, inBufferSize, outBufferSize, security);
	}

	//Strony kodowe Windows. .NET Framework ma je wbudowane.
	internal sealed class CodePagesEncodingProvider
	{
		//Strony, których oryginał nie obsługuje (zwraca wtedy null, a program używa UTF-8): 
		//utf-16, utf-16BE, utf-32, utf-32BE, us-ascii, iso-8859-1, utf-7, utf-8
		private static readonly int[] _excluded = [1200, 1201, 12000, 12001, 20127, 28591, 65000, 65001];

		public static CodePagesEncodingProvider Instance { get; } = new();

		public Encoding? GetEncoding(string name)
		{
			try
			{
				var encoding = Encoding.GetEncoding(name);
				return _excluded.Contains(encoding.CodePage) ? null : encoding;
			}
			catch (ArgumentException) { return null; } //nieznana nazwa
		}
	}

	internal static class Extensions
	{
		public static bool StartsWith(this string text, char value) => text.Length > 0 && text[0] == value;
		public static bool EndsWith(this string text, char value) => text.Length > 0 && text[text.Length - 1] == value;
		public static bool Contains(this string text, string value, StringComparison comparison) => text.IndexOf(value, comparison) >= 0;

		public static void Deconstruct<TKey, TValue>(this KeyValuePair<TKey, TValue> pair, out TKey key, out TValue value)
		{
			key = pair.Key;
			value = pair.Value;
		}

		//Poniższe metody pomijają cancel: odczytują dane, które są już w pamięci
		public static Task<string> ReadToEndAsync(this TextReader reader, CancellationToken cancel) => reader.ReadToEndAsync();
		public static Task<byte[]> ReadAsByteArrayAsync(this HttpContent content, CancellationToken cancel) => content.ReadAsByteArrayAsync();
		public static void CopyTo(this HttpContent content, Stream stream, TransportContext? context, CancellationToken cancel)
			=> content.CopyToAsync(stream, context).GetAwaiter().GetResult();

		public static void Write(this Stream stream, byte[] data) => stream.Write(data, 0, data.Length);
		public static Task WriteAsync(this Stream stream, byte[] data, CancellationToken cancel) => stream.WriteAsync(data, 0, data.Length, cancel);
	}

	//Rozszerzenia certyfikatu w JSON. W .NET 9 ich lista jest typowana (elementy: X509Extension), a w .NET Framework - nie,
	//i serializator dodałby do każdego elementu dodatkowe pola jego klasy pochodnej.
	internal sealed class ExtensionsJsonConverter : JsonConverter<X509ExtensionCollection>
	{
		public override X509ExtensionCollection Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
			=> throw new NotSupportedException();
		public override void Write(Utf8JsonWriter writer, X509ExtensionCollection value, JsonSerializerOptions options)
			=> JsonSerializer.Serialize(writer, value.Cast<X509Extension>(), options);
	}
}
