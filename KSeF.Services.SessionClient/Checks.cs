using KSeF.Services.Tests;

namespace KSeF.Services.SessionClient
{
	//Lista poleceń lokalnych, sprawdzanych w każdej sesji i na każdym koncie
	internal sealed class Checks(ServicesClient ksef, string? sharedFile)
	{
		private const string PLAIN = "WmHFvMOzxYLEhw=="; //"Zażółć" (UTF-8, Base64)
		private const string PASSWORD = "Hasło testowe";

		private readonly string _seal = Path.Combine(TestSettings.DataFolder, "seal.pfx");

		//Aby sprawdzić kolejne polecenie, dopisz do tej listy następny element.
		//Metoda ma zgłosić wyjątek, gdy coś jest nie tak. Tekst, który zwróci, pojawi się w wynikach.
		//Celowo brak #XadesSign z certyfikatem z magazynu Windows: mógłby wyświetlić okno z pytaniem o PIN,
		//którego w sesji 0 nikt nie zobaczy. Program czekałby wtedy w nieskończoność.
		public (string Name, Func<Task<string>> Run)[] All => [
			("#EncodeData z hasłem (AES)", EncodeWithPassword),
			("#EncodeData bez hasła (DAPI)", EncodeWithDapi),
			("#DecodeData danych z innej sesji (DAPI)", DecodeShared),
			("#CreateTestSeal (zapis do .pfx)", CreateSeal),
			("#GetCertificateProperties (odczyt .pfx)", ReadSeal),
			("#XadesSign (podpis plikiem .pfx)", Sign),
			("#CertificateToPem (eksport klucza z .pfx)", ExportKey)
		];

		private async Task<string> EncodeWithPassword()
		{
			var data = await ksef.SendAsync("#EncodeData", new { plainBase64 = PLAIN, pwd = PASSWORD });
			return await Decode(new { encryptedBase64 = data.GetProperty("encryptedBase64"), pwd = PASSWORD });
		}

		private async Task<string> EncodeWithDapi()
		{
			var data = await ksef.SendAsync("#EncodeData", new { plainBase64 = PLAIN });
			return await Decode(new { encryptedBase64 = data.GetProperty("encryptedBase64"), mix = data.GetProperty("mix") });
		}

		//Pierwszy wariant danego konta szyfruje dane do wspólnego pliku, a następne je odczytują
		private async Task<string> DecodeShared()
		{
			if (sharedFile == null) return "nie dotyczy tego konta";
			if (File.Exists(sharedFile)) return await Decode(new { encryptedBase64 = File.ReadAllText(sharedFile) });

			var data = await ksef.SendAsync("#EncodeData", new { plainBase64 = PLAIN, noMix = true });
			File.WriteAllText(sharedFile, data.GetProperty("encryptedBase64").GetString());
			return "zaszyfrowano dane dla następnych wariantów";
		}

		private async Task<string> CreateSeal()
		{
			await ksef.SendAsync("#CreateTestSeal", new { formalName = "Przykładowa Spółka", nip = "9999999999", saveTo = _seal });
			return "";
		}

		private async Task<string> ReadSeal()
		{
			var result = await ksef.SendAsync("#GetCertificateProperties", new { certificateFile = _seal });
			return Require(result.GetProperty("hasPrivateKey").GetBoolean(), "brak klucza prywatnego");
		}

		private async Task<string> Sign()
		{
			var signed = Path.Combine(TestSettings.DataFolder, "signed.xml");
			await ksef.SendAsync("#XadesSign", new { xmlContent = "<test>Zażółć</test>", certificateFile = _seal, dstFile = signed });
			return Require(File.ReadAllText(signed).Contains("SignatureValue"), "brak podpisu w pliku wynikowym");
		}

		private async Task<string> ExportKey()
		{
			var result = await ksef.SendAsync("#CertificateToPem", new { certificateFile = _seal });
			return Require(result.GetProperty("certificatePem").GetString()!.Contains("PRIVATE KEY"), "brak klucza prywatnego");
		}

		private async Task<string> Decode(object arguments)
		{
			var result = await ksef.SendAsync("#DecodeData", arguments);
			return Require(result.GetProperty("plainBase64").GetString() == PLAIN, "odszyfrowano inne dane, niż zaszyfrowano");
		}

		private static string Require(bool condition, string message) => condition ? "" : throw new InvalidDataException(message);
	}
}
