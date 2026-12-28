using System.Globalization;
using System.Text;

//Odczyt archiwum TAR: tyle z API System.Formats.Tar, ile używa polecenie DownloadInvoices
namespace System.Formats.Tar
{
	internal enum TarEntryType : byte
	{
		V7RegularFile = 0,
		RegularFile = (byte)'0',
		LongLink = (byte)'K',			//GNU: długi cel linku następnego elementu
		LongPath = (byte)'L',			//GNU: długa nazwa następnego elementu
		ExtendedAttributes = (byte)'x',	//PAX: atrybuty następnego elementu (np. path)
		GlobalExtendedAttributes = (byte)'g'
	}

	internal sealed class TarEntry(string name, TarEntryType type, Stream? data)
	{
		public string Name { get; } = name;
		public TarEntryType EntryType { get; } = type;
		public Stream? DataStream { get; } = data; //null, gdy element nie ma danych
	}

	internal sealed class TarReader(Stream archive, bool leaveOpen = false) : IDisposable
	{
		private const int BLOCK = 512;

		//Zwraca następny element archiwum, albo null, gdy nie ma ich więcej.
		//(Argument copyData nie ma tu znaczenia: dane elementu są zawsze kopiowane do pamięci)
		public async Task<TarEntry?> GetNextEntryAsync(bool copyData, CancellationToken cancel)
		{
			string? longName = null;	//nazwa z poprzedzającego elementu GNU lub PAX
			long? longSize = null;		//rozmiar z elementu PAX (pliki >= 8 GB)
			while (true)
			{
				var header = await ReadAsync(BLOCK, cancel, canEnd: true).ConfigureAwait(false);
				if (header == null || header.All(b => b == 0)) return null; //archiwum kończą bloki wypełnione zerami
				CheckSum(header);

				var type = (TarEntryType)header[156];
				var isMetadata = type is TarEntryType.LongPath or TarEntryType.LongLink or TarEntryType.ExtendedAttributes or TarEntryType.GlobalExtendedAttributes;
				var size = isMetadata ? ReadNumber(header, 124, 12) : longSize ?? ReadNumber(header, 124, 12);
				if (size < 0 || size > int.MaxValue - BLOCK) throw new InvalidDataException($"Unsupported size of a TAR entry ({size})");

				var data = (await ReadAsync((int)size, cancel).ConfigureAwait(false))!;
				await ReadAsync((int)((BLOCK - size % BLOCK) % BLOCK), cancel).ConfigureAwait(false); //dopełnienie do pełnego bloku

				switch (type)
				{
					case TarEntryType.LongPath:
						longName = ReadText(data, 0, data.Length);
						break;
					case TarEntryType.ExtendedAttributes:
						var attributes = ReadAttributes(data);
						if (attributes.TryGetValue("path", out var path)) longName = path;
						if (attributes.TryGetValue("size", out var text)) longSize = long.Parse(text, CultureInfo.InvariantCulture);
						break;
					case TarEntryType.LongLink:
					case TarEntryType.GlobalExtendedAttributes:
						break;
					default:
						return new TarEntry(longName ?? ReadName(header), type, size > 0 ? new MemoryStream(data) : null);
				}
			}
		}

		//Odczytuje dokładnie podaną liczbę bajtów. Zwraca null tylko wtedy, gdy canEnd = true, a strumień już się skończył
		private async Task<byte[]?> ReadAsync(int count, CancellationToken cancel, bool canEnd = false)
		{
			var buffer = new byte[count];
			int total = 0;
			while (total < count)
			{
				int read = await archive.ReadAsync(buffer, total, count - total, cancel).ConfigureAwait(false);
				if (read == 0) return canEnd && total == 0 ? null : throw new EndOfStreamException("Unexpected end of the TAR archive");
				total += read;
			}
			return buffer;
		}

		//Suma kontrolna nagłówka: suma jego bajtów, z polem sumy zastąpionym spacjami
		private static void CheckSum(byte[] header)
		{
			const int START = 148, LENGTH = 8;
			long sum = LENGTH * ' ';
			for (int i = 0; i < BLOCK; i++) if (i < START || i >= START + LENGTH) sum += header[i];
			if (sum != ReadNumber(header, START, LENGTH)) throw new InvalidDataException("Invalid checksum of a TAR header");
		}

		//Pełna nazwa z nagłówka. W formacie "ustar" jej początek może być w oddzielnym polu (prefix)
		private static string ReadName(byte[] header)
		{
			var name = ReadText(header, 0, 100);
			var isPosix = ReadText(header, 257, 6) == "ustar" && header[262] == 0; //w formacie GNU to pole ma inne znaczenie
			var prefix = isPosix ? ReadText(header, 345, 155) : "";
			return prefix == "" ? name : prefix + "/" + name;
		}

		//Tekst zakończony zerem (albo zajmujący całe pole)
		private static string ReadText(byte[] bytes, int start, int length)
		{
			var end = Array.IndexOf(bytes, (byte)0, start, length);
			return Encoding.UTF8.GetString(bytes, start, end < 0 ? length : end - start);
		}

		//Liczba zapisana cyframi ósemkowymi, albo (gdy jest ustawiony najwyższy bit) binarnie
		private static long ReadNumber(byte[] bytes, int start, int length)
		{
			long result = 0;
			if ((bytes[start] & 0x80) != 0)
			{
				result = bytes[start] & 0x3F;
				for (int i = start + 1; i < start + length; i++) result = checked(result * 256 + bytes[i]);
				return result;
			}
			foreach (char c in ReadText(bytes, start, length).Trim())
			{
				if (c is < '0' or > '7') throw new InvalidDataException("Invalid number in a TAR header");
				result = result * 8 + (c - '0');
			}
			return result;
		}

		//Atrybuty PAX: linie "<długość całej linii> <nazwa>=<wartość>\n"
		private static Dictionary<string, string> ReadAttributes(byte[] data)
		{
			var result = new Dictionary<string, string>();
			for (int start = 0; start < data.Length;)
			{
				int space = Array.IndexOf(data, (byte)' ', start);
				if (space < 0 || !int.TryParse(Encoding.ASCII.GetString(data, start, space - start), out int length)
							  || length <= space - start + 1 || start + length > data.Length) break;
				var line = Encoding.UTF8.GetString(data, space + 1, start + length - space - 1).TrimEnd('\n');
				int equals = line.IndexOf('=');
				if (equals > 0) result[line.Substring(0, equals)] = line.Substring(equals + 1);
				start += length;
			}
			return result;
		}

		public void Dispose() { if (!leaveOpen) archive.Dispose(); }
	}
}
