using System.Text;

namespace KSeF.Services.Tests.Connector
{
	//Ścieżki i stałe testów, które odwzorowują pracę programu Connector
	internal static class ConnectorSettings
	{
		public static string DataFolder { get; } = Directory.CreateDirectory(Path.Combine(TestSettings.DataFolder, "connector")).FullName;
		public static string CertsFolder { get; } = Path.Combine(DataFolder, "certs");
		public static string LogsFolder { get; } = Path.Combine(DataFolder, "logs");
		public static string StateFile { get; } = Path.Combine(DataFolder, "state.json");	//zaszyfrowane tokeny
		public static string EncryptedFile { get; } = Path.Combine(DataFolder, "encrypted.json"); //por. EncryptionTests
		public static string ShapesFolder { get; } = Path.Combine(DataFolder, "responses");	//por. ResponseShapes
		public static string InvoicesFolder { get; } = Path.Combine(DataFolder, "source");	//faktury zakupu: wzory dla TestInvoices

		//Strona kodowa, w której Connector odczytuje odpowiedzi
		public static Encoding Ansi { get; } = CodePagesEncodingProvider.Instance.GetEncoding(1250)!;

		//Czas w formacie, w jakim Connector przekazuje go do API (DateToStr() w VBA: czas lokalny, z przesunięciem UTC)
		public static string ToApiTime(DateTimeOffset time) => time.ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss.000zzz");

		//Tworzy nowy, pusty folder roboczy dla testu. Nazwa zawiera polskie litery i spację, jak bywa u użytkowników
		public static string NewFolder(string name)
		{
			var path = Path.Combine(DataFolder, "Wyniki testów", name);
			if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
			Directory.CreateDirectory(path);
			return path;
		}
	}
}
