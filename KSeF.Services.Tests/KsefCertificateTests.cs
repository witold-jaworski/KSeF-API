using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace KSeF.Services.Tests
{
	//Theory pomijana, gdy nie ma pliku z NIP dla testu certyfikatów KSeF (por. TestSettings.CertificateNip)
	public sealed class KsefCertificateTheoryAttribute : TheoryAttribute
	{
		public KsefCertificateTheoryAttribute()
		{
			if (TestSettings.CertificateNip == null) Skip = $"Brak pliku '{TestSettings.CertificateNipFile}' z numerem NIP";
		}
	}

	//Wydanie prawdziwego certyfikatu KSeF (w środowisku TEST) i uwierzytelnienie się nim.
	//Każde uruchomienie zużywa limit wniosków certyfikatowych, dlatego działa w kontekście innego NIP niż pozostałe testy.
	[Collection(KsefCollection.NAME)]
	public class KsefCertificateTests(KsefSession session)
	{
		private const string API = "/api/v2/certificates/";
		private const int IN_PROGRESS = 100;
		private const int SUCCESS = 200;
		private static readonly TimeSpan TIMEOUT = TimeSpan.FromSeconds(120);

		private ServicesClient Client => session.Client;

		//Pełny proces: CreateKsefCsr -> wniosek -> CompleteKSeFCertificate -> uwierzytelnienie nowym certyfikatem -> unieważnienie
		[KsefCertificateTheory]
		[InlineData("Rsa", ".pem")]
		[InlineData("ECDsa", ".pfx")]
		public async Task IssueAndUse(string encryption, string extension)
		{
			var nip = TestSettings.CertificateNip!;
			var folder = Directory.CreateDirectory(Path.Combine(TestSettings.DataFolder, "ksef-certificates")).FullName;

			//Wniosek wymaga uwierzytelnienia podpisem. Pieczęć testową tworzymy za każdym razem od nowa:
			var sealFile = Path.Combine(folder, "seal.pem");
			await Client.SendAsync("#CreateTestSeal", new
			{
				formalName = "KSeF.Services.Tests",
				nip,
				validFrom = DateTime.Today.AddDays(-1),
				validTo = DateTime.Today.AddDays(7),
				saveTo = sealFile
			});
			var accessToken = await AuthenticateAsync(nip, File.ReadAllText(sealFile));

			var limits = await Client.SendAsync(API + "limits", new { method = "GET", accessToken });
			Assert.True(limits.GetProperty("canRequest").GetBoolean(), $"Wyczerpany limit certyfikatów: {limits}");

			var csr = await Client.SendAsync("CreateKsefCsr", new { encryption, accessToken });
			var enrollment = await Client.SendAsync(API + "enrollments", new
			{
				method = "POST",
				body = $"{{'certificateName': 'KSeF Services Tests {encryption}', 'certificateType': 'Authentication', 'csr': '{csr.GetProperty("base64Csr").GetString()}'}}",
				accessToken
			});
			var serialNumber = await WaitForCertificateAsync(enrollment.GetProperty("referenceNumber").GetString()!, accessToken);

			try
			{
				var saveTo = Path.Combine(folder, "ksef-" + encryption + extension);
				File.Delete(saveTo); //plik z poprzedniego uruchomienia
				var completed = await Client.SendAsync("CompleteKSeFCertificate", new
				{
					serialNumber,
					encryption,
					base64Key = csr.GetProperty("base64Key").GetString(),
					saveTo,
					accessToken
				});
				var certificatePem = completed.GetProperty("certificatePem").GetString()!;

				//CreateFromPem sprawdza także, czy klucz prywatny pasuje do certyfikatu
				using var returned = X509Certificate2.CreateFromPem(certificatePem, certificatePem);
				using var saved = extension == ".pem" ? X509Certificate2.CreateFromPemFile(saveTo) : X509CertificateLoader.LoadPkcs12FromFile(saveTo, null);
				Assert.Equal(serialNumber, returned.SerialNumber, ignoreCase: true);
				Assert.Equal(returned.Thumbprint, saved.Thumbprint);
				Assert.True(saved.HasPrivateKey);

				//Ostateczny dowód: KSeF akceptuje podpis złożony nowym certyfikatem
				Assert.NotEmpty(await AuthenticateAsync(nip, certificatePem));
			}
			finally
			{
				await Client.SendAsync(API + serialNumber + "/revoke", new { method = "POST", body = "{'revocationReason': 'Superseded'}", accessToken });
			}

			await WaitForRevocationAsync(serialNumber, accessToken);
		}

		//Zwraca token dostępowy
		private async Task<string> AuthenticateAsync(string nip, string certificatePem)
		{
			var tokens = await session.AuthenticateAsync(nip, certificatePem);
			return tokens.GetProperty("accessToken").GetProperty("token").GetString()!;
		}

		//Czeka na wydanie certyfikatu, zwraca jego numer seryjny
		private async Task<string> WaitForCertificateAsync(string referenceNumber, string accessToken)
		{
			var deadline = DateTime.UtcNow + TIMEOUT;
			while (true)
			{
				var result = await Client.SendAsync(API + "enrollments/" + referenceNumber, new { method = "GET", accessToken });
				var code = result.GetProperty("status").GetProperty("code").GetInt32();
				if (code == SUCCESS) return result.GetProperty("certificateSerialNumber").GetString()!;
				if (code != IN_PROGRESS) throw new InvalidOperationException($"Enrollment failed: {result}");
				if (DateTime.UtcNow > deadline) throw new TimeoutException($"Certificate not issued in {TIMEOUT}: {result}");
				await Task.Delay(1000);
			}
		}

		//Czeka na zakończenie unieważniania certyfikatu. (Zaraz po wysłaniu żądania może mieć przejściowy status "Blocked")
		private async Task WaitForRevocationAsync(string serialNumber, string accessToken)
		{
			var deadline = DateTime.UtcNow + TIMEOUT;
			while (true)
			{
				var result = await Client.SendAsync(API + "query", new { method = "POST", body = $"{{'certificateSerialNumber': '{serialNumber}'}}", accessToken });
				var status = Assert.Single(result.GetProperty("certificates").EnumerateArray()).GetProperty("status").GetString();
				if (status == "Revoked") return;
				Assert.Equal("Blocked", status);
				if (DateTime.UtcNow > deadline) throw new TimeoutException($"Certificate not revoked in {TIMEOUT}: {result}");
				await Task.Delay(1000);
			}
		}
	}
}
