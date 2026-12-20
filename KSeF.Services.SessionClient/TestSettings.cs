namespace KSeF.Services.Tests
{
	//Ustawienia dla klasy ServicesClient (wspólnej z projektem KSeF.Services.Tests). Tutaj pochodzą z argumentów programu
	internal static class TestSettings
	{
		public static string ServicesFolder { get; set; } = ""; //folder z programem KSeF.Services.exe
		public static string DataFolder { get; set; } = "";     //folder na dane robocze
		public static string CertsFolder => Path.Combine(DataFolder, "certs");
		public static string LogsFolder => Path.Combine(DataFolder, "logs");
	}
}
