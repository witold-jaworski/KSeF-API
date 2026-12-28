using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace KSeF.Services.Tests
{
	//Wspólny dla testów certyfikatów: program działający w trybie lokalnym (bez połączeń z KSeF)
	public sealed class LocalSession : IAsyncLifetime
	{
		private ServicesClient? _client;
		public ServicesClient Client => _client ?? throw new InvalidOperationException("KSeF.Services is not running");
		public string Folder { get; } = Path.Combine(TestSettings.DataFolder, "certificates");

		public async Task InitializeAsync()
		{
			if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
			Directory.CreateDirectory(Folder);
			_client = await ServicesClient.StartAsync("Local:TEST");
		}

		public async Task DisposeAsync() { if (_client != null) await _client.DisposeAsync(); }
	}

	//Polecenia, które wczytują i zapisują certyfikaty oraz klucze prywatne: wszystkie formaty, z hasłem i bez, RSA i ECDSA.
	//Wzorcem jest .NET 9, w którym działają same testy: tworzy pliki dla programu i odczytuje te, które program zapisał.
	//(Wariant net48 programu ma do tego własny kod - por. folder KSeF.Services\Net48)
	public class CertificateTests(LocalSession session) : IClassFixture<LocalSession>
	{
		private const string PWD = "Hasło: żółć 1";
		private const string SUBJECT = "CN=Zażółć Test, SERIALNUMBER=TINPL-9999999999, G=Jan, SN=Żółw, O=\"Firma, Spółka\", C=PL";

		//SignedXml z .NET nie zna podpisów ECDSA, więc trzeba je dodać, aby umiał je sprawdzić
		static CertificateTests() => CryptoConfig.AddAlgorithm(typeof(EcdsaSha256Description), "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha256");

		private ServicesClient Client => session.Client;
		private string NewFile(string extension) => Path.Combine(session.Folder, Guid.NewGuid().ToString("N") + extension);

		//------------------------------------ Odczyt --------------------------------------

		//Formaty kluczy PEM. "Minimal" to klucz EC bez części publicznej
		public static TheoryData<bool, string> KeyFormats()
		{
			var result = new TheoryData<bool, string>();
			foreach (var ecdsa in new[] { false, true })
				foreach (var format in new[] { "Pkcs8", "Traditional", "AES256-SHA256", "AES192-SHA384", "AES128-SHA512", "AES256-SHA1", "3DES-PKCS12" }) result.Add(ecdsa, format);
			result.Add(true, "Minimal");
			result.Add(true, "Pkcs8-Minimal");
			return result;
		}

		[Theory]
		[MemberData(nameof(KeyFormats))]
		public async Task ReadPem(bool ecdsa, string format)
		{
			using var certificate = Create(ecdsa);
			using var key = GetKey(certificate);
			var certificatePem = certificate.ExportCertificatePem();
			var privateKeyPem = ExportKey(key, format, out var password);

			//Klucz podany oddzielnie:
			CheckPem(certificate, await Client.SendAsync("#CertificateToPem", new { certificatePem, privateKeyPem, password }));
			//...w tym samym tekście, ze znakami CR LF:
			CheckPem(certificate, await Client.SendAsync("#CertificateToPem",
											new { certificatePem = (certificatePem + '\n' + privateKeyPem + '\n').ReplaceLineEndings("\r\n"), password }));
			//...i w plikach:
			string certificateFile = NewFile(".crt"), privateKeyFile = NewFile(".key");
			File.WriteAllText(certificateFile, certificatePem);
			File.WriteAllText(privateKeyFile, privateKeyPem);
			CheckPem(certificate, await Client.SendAsync("#CertificateToPem", new { certificateFile, privateKeyFile, password }));

			await SignAsync(certificate, new { xmlContent = "<test>Zażółć</test>", certificateFile, privateKeyFile, password });
		}

		[Theory]
		[InlineData(false, ".pfx", null)]
		[InlineData(false, ".p12", PWD)]
		[InlineData(true, ".pfx", PWD)]
		[InlineData(true, ".p12", null)]
		public async Task ReadPfx(bool ecdsa, string extension, string? password)
		{
			using var certificate = Create(ecdsa);
			var certificateFile = NewFile(extension);
			File.WriteAllBytes(certificateFile, certificate.Export(X509ContentType.Pfx, password));

			CheckPem(certificate, await Client.SendAsync("#CertificateToPem", new { certificateFile, password }));
			var properties = await Client.SendAsync("#GetCertificateProperties", new { certificateFile, password });
			Assert.True(properties.GetProperty("hasPrivateKey").GetBoolean());
			await SignAsync(certificate, new { xmlContent = "<test>Zażółć</test>", certificateFile, password });
		}

		//Metadane certyfikatu, porównane z odczytanymi przez .NET 9
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public async Task GetProperties(bool ecdsa)
		{
			using var certificate = Create(ecdsa);
			var properties = await Client.SendAsync("#GetCertificateProperties", new { certificatePem = certificate.ExportCertificatePem() });

			Assert.False(properties.GetProperty("hasPrivateKey").GetBoolean());
			Assert.Equal("Zażółć Test", properties.GetProperty("name").GetString());
			Assert.Equal(certificate.SerialNumber, properties.GetProperty("serialNumber").GetString());
			Assert.Equal(certificate.Thumbprint, properties.GetProperty("fingerprint").GetString());
			Assert.Equal(certificate.NotBefore.ToString("yyyy-MM-dd"), properties.GetProperty("validFrom").GetString());
			Assert.Equal(certificate.NotAfter.ToString("yyyy-MM-dd"), properties.GetProperty("validTo").GetString());
			Assert.Equal($"{certificate.PublicKey.Oid.Value} ({certificate.PublicKey.Oid.FriendlyName})", properties.GetProperty("publicKeyOid").GetString());
			Assert.Equal("Jan", properties.GetProperty("subject").GetProperty("G").GetString());

			var extensions = properties.GetProperty("extensions");
			Assert.Equal(certificate.Extensions.Count, extensions.GetArrayLength());
			foreach (var (expected, actual) in certificate.Extensions.Zip(extensions.EnumerateArray()))
			{
				Assert.Equal(["critical", "oid", "rawData"], actual.EnumerateObject().Select(p => p.Name).Order());
				Assert.Equal(expected.Critical, actual.GetProperty("critical").GetBoolean());
				Assert.Equal(expected.Oid!.Value, actual.GetProperty("oid").GetProperty("value").GetString());
				Assert.Equal(expected.RawData, actual.GetProperty("rawData").GetBytesFromBase64());
			}
		}

		//------------------------------------ Błędy --------------------------------------

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public async Task RejectWrongKey(bool ecdsa)
		{
			using var certificate = Create(ecdsa);
			using var key = GetKey(certificate);
			using var otherCertificate = Create(ecdsa);
			using var otherKey = GetKey(otherCertificate);
			var certificatePem = certificate.ExportCertificatePem();

			//Złe hasło
			var error = await Assert.ThrowsAsync<ServicesException>(() => Client.SendAsync("#CertificateToPem",
							new { certificatePem, privateKeyPem = ExportKey(key, "AES256-SHA256", out _), password = "inne" }));
			Assert.Equal("System.Security.Cryptography.CryptographicException", error.InternalType);
			Assert.Contains("password may be incorrect", error.Message);

			//Klucz od innego certyfikatu
			error = await Assert.ThrowsAsync<ServicesException>(() => Client.SendAsync("#CertificateToPem",
							new { certificatePem, privateKeyPem = ExportKey(otherKey, "Pkcs8", out _) }));
			Assert.Equal("System.Security.Cryptography.CryptographicException", error.InternalType);
			Assert.Contains("the key does not match the certificate", error.Message);

			//Klucz zaszyfrowany, a nie podano hasła
			error = await Assert.ThrowsAsync<ServicesException>(() => Client.SendAsync("#CertificateToPem",
							new { certificatePem, privateKeyPem = ExportKey(key, "AES256-SHA256", out _) }));
			Assert.Equal("System.Security.Cryptography.CryptographicException", error.InternalType);

			//To nie jest certyfikat
			error = await Assert.ThrowsAsync<ServicesException>(() => Client.SendAsync("#CertificateToPem", new { certificatePem = "abc" }));
			Assert.Equal("System.Security.Cryptography.CryptographicException", error.InternalType);

			//Złe hasło pliku PFX
			var certificateFile = NewFile(".pfx");
			File.WriteAllBytes(certificateFile, certificate.Export(X509ContentType.Pfx, PWD));
			error = await Assert.ThrowsAsync<ServicesException>(() => Client.SendAsync("#CertificateToPem", new { certificateFile, password = "inne" }));
			Assert.Equal("System.Security.Cryptography.CryptographicException", error.InternalType);
		}

		//------------------------------------ Zapis --------------------------------------

		[Theory]
		[InlineData(false, null)]
		[InlineData(false, PWD)]
		[InlineData(true, null)]
		[InlineData(true, PWD)]
		public async Task Save(bool ecdsa, string? password)
		{
			using var certificate = Create(ecdsa);
			using var key = GetKey(certificate);
			var certificatePem = certificate.ExportCertificatePem() + '\n' + ExportKey(key, "Pkcs8", out _);

			foreach (var extension in new[] { ".pfx", ".p12" })
			{
				var saveTo = NewFile(extension);
				await Client.SendAsync("#CertificateFromPem", new { certificatePem, password, saveTo });
				using var saved = X509CertificateLoader.LoadPkcs12FromFile(saveTo, password);
				CheckKey(certificate, saved);
			}

			var result = await Client.SendAsync("#CertificateFromPem", new { certificatePem, password });
			CheckPem(certificate, result, password);

			var file = NewFile(".pem");
			await Client.SendAsync("#CertificateFromPem", new { certificatePem, password, saveTo = file });
			CheckPem(certificate, File.ReadAllText(file), File.ReadAllText(file), password);

			file = NewFile(".crt");
			await Client.SendAsync("#CertificateFromPem", new { certificatePem, password, saveTo = file });
			CheckPem(certificate, File.ReadAllText(file), File.ReadAllText(Path.ChangeExtension(file, ".key")), password);
		}

		//Certyfikaty testowe tworzone przez program
		[Theory]
		[InlineData("Rsa", ".pem")]
		[InlineData("Rsa", ".pfx")]
		[InlineData("Rsa", ".p12")]
		[InlineData("ECDsa", ".pem")]
		[InlineData("ECDsa", ".pfx")]
		[InlineData("ECDsa", ".p12")]
		public async Task CreateTestCertificates(string encryption, string extension)
		{
			var seal = NewFile(extension);
			await Client.SendAsync("#CreateTestSeal", new { formalName = "Przykładowa Spółka", nip = TestSettings.NIP, encryption, saveTo = seal });
			var signature = NewFile(extension);
			await Client.SendAsync("#CreateTestSignature", new { name = "Józef", surname = "Żółć", nip = TestSettings.NIP, encryption, saveTo = signature });

			foreach (var (file, name) in new[] { (seal, "Przykładowa Spółka"), (signature, "Żółć") })
			{
				using var certificate = extension == ".pem" ? X509Certificate2.CreateFromPemFile(file) : X509CertificateLoader.LoadPkcs12FromFile(file, null);
				Assert.True(certificate.HasPrivateKey);
				Assert.Equal(encryption == "ECDsa", certificate.GetECDsaPrivateKey() != null);
				Assert.Contains(name, certificate.Subject);
				Assert.Contains(TestSettings.NIP, certificate.Subject);
				CheckKey(certificate, certificate);
				await SignAsync(certificate, new { xmlContent = "<test/>", certificateFile = file });
			}
		}

		//------------------------------------ Metody pomocnicze --------------------------------------

		private static X509Certificate2 Create(bool ecdsa)
		{
			CertificateRequest request;
			if (ecdsa) request = new(SUBJECT, ECDsa.Create(ECCurve.NamedCurves.nistP256), HashAlgorithmName.SHA256);
			else request = new(SUBJECT, RSA.Create(2048), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
			request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
			request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
			return request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1));
		}

		private static AsymmetricAlgorithm GetKey(X509Certificate2 certificate) =>
								(AsymmetricAlgorithm?)certificate.GetECDsaPrivateKey() ?? certificate.GetRSAPrivateKey()!;

		private static string ExportKey(AsymmetricAlgorithm key, string format, out string? password)
		{
			password = null;
			switch (format)
			{
				case "Pkcs8": return key.ExportPkcs8PrivateKeyPem();
				case "Traditional": return key is ECDsa ec ? ec.ExportECPrivateKeyPem() : ((RSA)key).ExportRSAPrivateKeyPem();
				case "Minimal":
				case "Pkcs8-Minimal":
					var writer = new AsnWriter(AsnEncodingRules.DER);
					using (writer.PushSequence())
					{
						writer.WriteInteger(1);
						writer.WriteOctetString(((ECDsa)key).ExportParameters(true).D);
						if (format == "Minimal")
							using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0))) writer.WriteObjectIdentifier("1.2.840.10045.3.1.7");
					}
					if (format == "Minimal") return PemEncoding.WriteString("EC PRIVATE KEY", writer.Encode());
					var curve = new AsnWriter(AsnEncodingRules.DER);
					curve.WriteObjectIdentifier("1.2.840.10045.3.1.7");
					return PemEncoding.WriteString("PRIVATE KEY", new Pkcs8PrivateKeyInfo(new Oid("1.2.840.10045.2.1"), curve.Encode(), writer.Encode()).Encode());
			}
			password = PWD;
			return key.ExportEncryptedPkcs8PrivateKeyPem(password, format switch
			{
				"AES256-SHA256" => new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 2048),
				"AES192-SHA384" => new(PbeEncryptionAlgorithm.Aes192Cbc, HashAlgorithmName.SHA384, 1000),
				"AES128-SHA512" => new(PbeEncryptionAlgorithm.Aes128Cbc, HashAlgorithmName.SHA512, 1000),
				"AES256-SHA1" => new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA1, 1000),
				"3DES-PKCS12" => new(PbeEncryptionAlgorithm.TripleDes3KeyPkcs12, HashAlgorithmName.SHA1, 2000),
				_ => throw new ArgumentException(format)
			});
		}

		private static void CheckPem(X509Certificate2 expected, JsonElement result, string? password = null)
		{
			var pem = result.GetProperty("certificatePem").GetString()!;
			CheckPem(expected, pem, pem, password);
		}

		private static void CheckPem(X509Certificate2 expected, string certificatePem, string keyPem, string? password)
		{
			using var certificate = password == null ? X509Certificate2.CreateFromPem(certificatePem, keyPem)
													 : X509Certificate2.CreateFromEncryptedPem(certificatePem, keyPem, password);
			CheckKey(expected, certificate);
		}

		//Czy to ten sam certyfikat, a jego klucz prywatny pasuje do klucza publicznego oryginału?
		private static void CheckKey(X509Certificate2 expected, X509Certificate2 actual)
		{
			byte[] data = [1, 2, 3];
			Assert.Equal(expected.Thumbprint, actual.Thumbprint);
			using var ecdsa = actual.GetECDsaPrivateKey();
			if (ecdsa != null)
				Assert.True(expected.GetECDsaPublicKey()!.VerifyData(data, ecdsa.SignData(data, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256));
			else
				Assert.True(expected.GetRSAPublicKey()!.VerifyData(data,
					actual.GetRSAPrivateKey()!.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
		}

		//Podpisuje XML i sprawdza podpis
		private async Task SignAsync(X509Certificate2 certificate, object arguments)
		{
			var result = await Client.SendAsync("#XadesSign", arguments);
			var document = new XmlDocument() { PreserveWhitespace = true };
			document.LoadXml(Encoding.UTF8.GetString(result.GetProperty("base64Content").GetBytesFromBase64()));
			var signed = new SignedXml(document);
			signed.LoadXml((XmlElement)document.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl)[0]!);
			Assert.True(signed.CheckSignature(certificate, verifySignatureOnly: true));
		}

		public sealed class EcdsaSha256Description : SignatureDescription
		{
			public EcdsaSha256Description() => KeyAlgorithm = typeof(ECDsa).AssemblyQualifiedName;
			public override HashAlgorithm CreateDigest() => SHA256.Create();
			public override AsymmetricSignatureDeformatter CreateDeformatter(AsymmetricAlgorithm key) => new EcdsaDeformatter((ECDsa)key);
		}

		private sealed class EcdsaDeformatter(ECDsa key) : AsymmetricSignatureDeformatter
		{
			public override void SetHashAlgorithm(string strName) { }
			public override void SetKey(AsymmetricAlgorithm key) { }
			public override bool VerifySignature(byte[] rgbHash, byte[] rgbSignature) => key.VerifyHash(rgbHash, rgbSignature);
		}
	}
}
