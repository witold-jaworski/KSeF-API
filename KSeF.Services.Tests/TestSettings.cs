using System.Reflection;

namespace KSeF.Services.Tests
{
	//Stałe i ścieżki, wykorzystywane przez wszystkie testy
	internal static class TestSettings
	{
		//UWAGA: testy wolno wykonywać wyłącznie w środowisku TEST. Dlatego to stała, a nie parametr konfiguracji.
		public const string TARGET = "TEST";
		public const string NIP = "9999999999"; //Kontekst, w którym działają testy

		//Folder ze skompilowanym KSeF.Services.exe. Aby sprawdzić inną wersję programu, wpisz jej folder w zmienną środowiskową KSEF_SERVICES_FOLDER
		public static string ServicesFolder { get; } = Path.TrimEndingDirectorySeparator(
			Environment.GetEnvironmentVariable("KSEF_SERVICES_FOLDER") is { Length: > 0 } folder ? Path.GetFullPath(folder) : GetPath("ServicesFolder"));

		//Folder z przykładowymi skryptami JScript
		public static string ScriptsFolder { get; } = GetPath("ScriptsFolder");

		//Folder na pliki robocze testów. Zawiera klucz prywatny i tokeny, więc jest ignorowany przez Git!
		public static string DataFolder { get; } = GetPath("DataFolder");
		public static string CertsFolder { get; } = Path.Combine(DataFolder, "certs"); //klucze publiczne KSeF
		public static string LogsFolder { get; } = Path.Combine(DataFolder, "logs");   //logi KSeF.Services
		public static string SealFile { get; } = Path.Combine(DataFolder, "seal.pem"); //pieczęć testowa (z kluczem prywatnym)
		public static string RefreshTokenFile { get; } = Path.Combine(DataFolder, "refreshToken.json"); //ostatnio uzyskany refresh token

		//Zwraca ścieżkę wpisaną do zestawu podczas kompilacji (por. elementy AssemblyMetadata w *.csproj)
		private static string GetPath(string key)
		{
			var value = typeof(TestSettings).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value;
			return Path.GetFullPath(value!);
		}
	}
}
