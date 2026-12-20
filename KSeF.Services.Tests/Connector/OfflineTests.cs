using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace KSeF.Services.Tests.Connector
{
	//Faktury offline: linki dla kodów QR I i QR II, program w trybie "Local:TEST" (scenariusz S7)
	[Collection(KsefCollection.NAME)]
	public class OfflineTests
	{
		private const string SELLER = "5265877635"; //inny niż NIP kontekstu

		[Theory]
		[InlineData(true)]  //klucz ECDsa: typowy certyfikat offline
		[InlineData(false)] //klucz RSA
		public void CreateQrLinks(bool ecdsa)
		{
			var file = Path.Combine(ConnectorSettings.NewFolder("offline"), "Faktura żółta 1-2026.xml");
			File.WriteAllText(file, $"""
				<?xml version="1.0" encoding="UTF-8"?>
				<Faktura xmlns="http://crd.gov.pl/wzor/2025/06/25/13775/"><Podmiot1><DaneIdentyfikacyjne><NIP>{SELLER}</NIP><Nazwa>Żółć</Nazwa>
				</DaneIdentyfikacyjne></Podmiot1><Fa><P_1>2026-02-03</P_1></Fa></Faktura>
				""");
			var hash = ToBase64Url(SHA256.HashData(File.ReadAllBytes(file)));

			using var session = new ConnectorSession(offline: true);
			var certificatePem = session.GetCertificate(offline: ecdsa);
			using var certificate = X509Certificate2.CreateFromPem(certificatePem);

			var properties = session.Invoke("#GetCertificateProperties", new() { ["certificatePem"] = certificatePem });
			Assert.True(properties["hasPrivateKey"]!.GetValue<bool>());
			Assert.Equal(certificate.SerialNumber, properties["serialNumber"]!.GetValue<string>(), ignoreCase: true);
			Assert.True(DateTime.Parse(properties["validTo"]!.GetValue<string>()) > DateTime.Now);
			Assert.Equal("Zażółć Testy Connectora", properties["subject"]!["O"]!.GetValue<string>());

			//QR I:
			var link = session.Invoke("#GetInvoiceQrLink", new() { ["invoiceFile"] = file })["linkUrl"]!.GetValue<string>();
			Assert.EndsWith($"/invoice/{SELLER}/03-02-2026/{hash}", link);

			//QR II (zawiera podpis, za każdym razem inny):
			link = session.Invoke("#GetCertificateQrLink", new()
			{
				["invoiceFile"] = file,
				["certificatePem"] = certificatePem,
				["contextNip"] = TestSettings.NIP
			})["linkUrl"]!.GetValue<string>();
			var position = link.LastIndexOf('/');
			Assert.EndsWith($"/certificate/Nip/{TestSettings.NIP}/{SELLER}/{certificate.SerialNumber}/{hash}", link[..position]);
			Assert.True(Verify(certificate, Encoding.UTF8.GetBytes(link[..position].Replace("https://", "")), link[(position + 1)..]));

			Assert.True(session.Client.Stop());
		}

		//Sprawdza podpis linku QR II kluczem publicznym certyfikatu
		private static bool Verify(X509Certificate2 certificate, byte[] data, string signature)
		{
			var bytes = Convert.FromBase64String(signature.Replace('-', '+').Replace('_', '/').PadRight((signature.Length + 3) / 4 * 4, '='));
			using var ecdsa = certificate.GetECDsaPublicKey();
			if (ecdsa != null) return ecdsa.VerifyData(data, bytes, HashAlgorithmName.SHA256);
			using var rsa = certificate.GetRSAPublicKey()!;
			return rsa.VerifyData(data, bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
		}

		private static string ToBase64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
	}
}
