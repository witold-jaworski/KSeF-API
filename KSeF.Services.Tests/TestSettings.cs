using System.Reflection;

namespace KSeF.Services.Tests
{
	//Stałe i ścieżki, wykorzystywane przez wszystkie testy
	internal static class TestSettings
	{
		//UWAGA: testy wolno wykonywać wyłącznie w środowisku TEST. Dlatego to stała, a nie parametr konfiguracji.
		public const string TARGET = "TEST";
		public const string NIP = "9999999999"; //Kontekst, w którym działają testy

		//Folder ze sprawdzanym KSeF.Services.exe. Domyślnie to ostatnia kompilacja wariantu net48. Inny wskazuje zmienna środowiskowa KSEF_SERVICES_FOLDER:
		//może to być nazwa wariantu ("net48", "net9.0"), albo ścieżka do folderu, np. z opublikowaną wersją programu
		public static string ServicesFolder { get; } = GetServicesFolder(Environment.GetEnvironmentVariable("KSEF_SERVICES_FOLDER"));

		//Folder z przykładowymi skryptami JScript
		public static string ScriptsFolder { get; } = GetPath("ScriptsFolder");

		//Folder z listami bibliotek otwieranych przy starcie programu
		public static string PreloadFolder { get; } = GetPath("PreloadFolder");

		//Folder na pliki robocze testów. Zawiera klucz prywatny i tokeny, więc jest ignorowany przez Git!
		public static string DataFolder { get; } = GetPath("DataFolder");
		public static string CertsFolder { get; } = Path.Combine(DataFolder, "certs"); //klucze publiczne KSeF
		public static string LogsFolder { get; } = Path.Combine(DataFolder, "logs");   //logi KSeF.Services
		public static string SealFile { get; } = Path.Combine(DataFolder, "seal.pem"); //pieczęć testowa (z kluczem prywatnym)
		public static string RefreshTokenFile { get; } = Path.Combine(DataFolder, "refreshToken.json"); //ostatnio uzyskany refresh token

		//NIP dla testu wydawania certyfikatów KSeF (por. KsefCertificateTests.cs). Gdy nie ma tego pliku - null, a test jest pomijany
		public static string CertificateNipFile { get; } = Path.Combine(DataFolder, "ksefCertificateNip.txt");
		public static string? CertificateNip { get; } = File.Exists(CertificateNipFile) ? File.ReadAllText(CertificateNipFile).Trim() : null;

		private static string GetServicesFolder(string? name)
		{
			if (string.IsNullOrEmpty(name)) name = "net48";
			var folder = name is "net48" or "net9.0" ? Path.Combine(GetPath("BuildFolder"), name) : Path.GetFullPath(name);
			return Path.TrimEndingDirectorySeparator(folder);
		}

		//Zwraca ścieżkę wpisaną do zestawu podczas kompilacji (por. elementy AssemblyMetadata w *.csproj)
		private static string GetPath(string key)
		{
			var value = typeof(TestSettings).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value;
			return Path.GetFullPath(value!);
		}
	}
}
