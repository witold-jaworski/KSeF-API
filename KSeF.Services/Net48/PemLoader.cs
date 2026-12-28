using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace KSeF.Services.Net48
{
	//Odczyt i zapis certyfikatów i kluczy prywatnych w formacie PEM. W .NET 9 robią to metody klas X509Certificate2, RSA i ECDsa.
	//Wyjątki mają te same typy, a komunikaty - tę samą treść, co w .NET 9.
	internal static class PemLoader
	{
		private const string RSA_OID = "1.2.840.113549.1.1.1";
		private const string EC_OID = "1.2.840.10045.2.1";

		private const string CERTIFICATE = "CERTIFICATE";
		private const string PRIVATE_KEY = "PRIVATE KEY";						//PKCS#8
		private const string ENCRYPTED_PRIVATE_KEY = "ENCRYPTED PRIVATE KEY";	//PKCS#8, zaszyfrowany hasłem
		private const string RSA_PRIVATE_KEY = "RSA PRIVATE KEY";				//PKCS#1
		private const string EC_PRIVATE_KEY = "EC PRIVATE KEY";					//SEC1
		private const int LINE_LENGTH = 64;
		private const string NO_KEY = "The key contents do not contain a PEM, the content is malformed, or the key does not match the certificate.";

		private static readonly Regex _sections = new(@"-----BEGIN (?<label>[^-\r\n]+)-----(?<data>[A-Za-z0-9+/=\s]*)-----END \k<label>-----",
														RegexOptions.CultureInvariant);

		//Zwraca pierwszą sekcję PEM o jednej z podanych nazw (null, gdy takiej nie ma)
		private static (string Label, byte[] Data)? Find(string pem, params string[] labels)
		{
			foreach (Match match in _sections.Matches(pem))
			{
				var label = match.Groups["label"].Value;
				if (!labels.Contains(label)) continue;
				try { return (label, Convert.FromBase64String(match.Groups["data"].Value)); }
				catch (FormatException) { } //.NET 9 także pomija niepoprawne sekcje
			}
			return null;
		}

		//Zapisuje dane w formacie PEM (znaki nowej linii: LF)
		private static string Write(string label, byte[] data)
		{
			var base64 = Convert.ToBase64String(data);
			var result = new StringBuilder($"-----BEGIN {label}-----\n");
			for (int i = 0; i < base64.Length; i += LINE_LENGTH)
				result.Append(base64, i, Math.Min(LINE_LENGTH, base64.Length - i)).Append('\n');
			return result.Append($"-----END {label}-----").ToString();
		}

		//Wczytuje sam certyfikat
		public static X509Certificate2 Load(string certPem)
		{
			var section = Find(certPem, CERTIFICATE)
				?? throw new CryptographicException("The certificate contents do not contain a PEM with a CERTIFICATE label, or the content is malformed.");
			return X509CertificateLoader.LoadCertificate(section.Data);
		}

		//Wczytuje certyfikat i jego klucz prywatny
		//Argumenty:
		//	certPem:	tekst z certyfikatem
		//	keyPem:		tekst z kluczem prywatnym (może to być ten sam tekst)
		//	pwd:		hasło klucza. Pusty tekst: klucz nie jest zaszyfrowany
		public static X509Certificate2 Load(string certPem, string keyPem, string pwd)
		{
			using var certificate = Load(certPem);
			var algorithm = certificate.PublicKey.Oid.Value;
			string[] labels = algorithm switch
			{
				RSA_OID => [RSA_PRIVATE_KEY, PRIVATE_KEY],
				EC_OID => [EC_PRIVATE_KEY, PRIVATE_KEY],
				_ => throw new CryptographicException($"'{algorithm}' is not a known key algorithm.")
			};
			if (pwd.Length > 0) labels = [ENCRYPTED_PRIVATE_KEY];

			var (label, data) = Find(keyPem, labels)
				?? throw new CryptographicException(NO_KEY);

			if (label is PRIVATE_KEY or ENCRYPTED_PRIVATE_KEY)
			{
				var pkcs8 = label == PRIVATE_KEY ? Pkcs8PrivateKeyInfo.Decode(data)
												 : Pkcs8PrivateKeyInfo.DecryptAndDecode(pwd, data);
				if (pkcs8.AlgorithmId != algorithm)
					throw new CryptographicException(NO_KEY);
				data = pkcs8.PrivateKeyBytes;
				if (algorithm == EC_OID)
				{
					using var key = KeyFormats.CreateECDsa(KeyFormats.ReadECPrivateKey(data, KeyFormats.ReadCurve(pkcs8.AlgorithmParameters)));
					return Join(certificate, c => c.CopyWithPrivateKey(key));
				}
			}

			if (algorithm == RSA_OID)
			{
				using var rsa = new RSACng();
				rsa.ImportParameters(KeyFormats.ReadRSAPrivateKey(data));
				return Join(certificate, c => c.CopyWithPrivateKey(rsa));
			}
			using var ecdsa = KeyFormats.CreateECDsa(KeyFormats.ReadECPrivateKey(data, null));
			return Join(certificate, c => c.CopyWithPrivateKey(ecdsa));
		}

		//Łączy certyfikat z kluczem. Klucz od innego certyfikatu zgłasza taki sam wyjątek, jak w .NET 9
		private static X509Certificate2 Join(X509Certificate2 certificate, Func<X509Certificate2, X509Certificate2> copy)
		{
			try { return copy(certificate); }
			catch (ArgumentException ex) { throw new CryptographicException(NO_KEY, ex); }
		}

		//------------------ Metody rozszerzające: nazwy i argumenty takie jak w .NET 9 -------------------

		public static string ExportCertificatePem(this X509Certificate2 certificate) => Write(CERTIFICATE, certificate.RawData);

		public static string ExportRSAPrivateKeyPem(this RSA key) => Write(RSA_PRIVATE_KEY, KeyFormats.WriteRSAPrivateKey(KeyFormats.Export(key)));
		public static string ExportECPrivateKeyPem(this ECDsa key) => Write(EC_PRIVATE_KEY, KeyFormats.WriteECPrivateKey(KeyFormats.Export(key), true));

		public static string ExportPkcs8PrivateKeyPem(this AsymmetricAlgorithm key) => Write(PRIVATE_KEY, ToPkcs8(key).Encode());
		//Szyfrowanie jest zawsze takie, jakiego używa program (AES-256, SHA-256). Z <parameters> pochodzi tylko liczba iteracji
		public static string ExportEncryptedPkcs8PrivateKeyPem(this AsymmetricAlgorithm key, string password, PbeParameters parameters)
			=> Write(ENCRYPTED_PRIVATE_KEY, ToPkcs8(key).Encrypt(password, parameters.IterationCount));

		public static void ImportRSAPrivateKey(this RSA key, byte[] source, out int bytesRead)
		{
			key.ImportParameters(KeyFormats.ReadRSAPrivateKey(source));
			bytesRead = source.Length;
		}

		public static void ImportECPrivateKey(this ECDsa key, byte[] source, out int bytesRead)
		{
			using var imported = KeyFormats.CreateECDsa(KeyFormats.ReadECPrivateKey(source, null));
			key.ImportParameters(imported.ExportParameters(true)); //tu klucz ma już część publiczną, której mogło nie być w <source>
			bytesRead = source.Length;
		}

		private static Pkcs8PrivateKeyInfo ToPkcs8(AsymmetricAlgorithm key)
		{
			switch (key)
			{
				case RSA rsa:
					return new(RSA_OID, KeyFormats.DerNull, KeyFormats.WriteRSAPrivateKey(KeyFormats.Export(rsa)));
				case ECDsa ecdsa:
					var parameters = KeyFormats.Export(ecdsa);
					return new(EC_OID, KeyFormats.WriteCurve(parameters.Curve), KeyFormats.WriteECPrivateKey(parameters, false));
				default:
					throw new NotSupportedException($"Cannot export the key of {key.GetType()}");
			}
		}
	}
}
