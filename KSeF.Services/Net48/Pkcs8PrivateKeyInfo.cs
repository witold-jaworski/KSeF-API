using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Text;

namespace KSeF.Services.Net48
{
	//Klucz prywatny w formacie PKCS#8, także zaszyfrowany hasłem. Składowe takie jak w klasie .NET 9 o tej samej nazwie
	//(pakiet System.Security.Cryptography.Pkcs nie zawiera jej w wersji dla .NET Framework).
	//Obsługiwane szyfrowanie:
	//	PBES2:				PBKDF2 (HMAC SHA-1, SHA-256, SHA-384, SHA-512) z AES lub 3DES,
	//	PBES1 i PKCS#12:	starsze metody z DES i 3DES. (.NET 9 obsługuje jeszcze RC2 - tu ich brak).
	internal sealed class Pkcs8PrivateKeyInfo(string algorithm, byte[]? parameters, byte[] key)
	{
		private const int MAX_ITERATIONS = 10_000_000; //ochrona przed "zawieszeniem" programu przez uszkodzony plik
		private const string PBES2 = "1.2.840.113549.1.5.13";
		private const string PBKDF2 = "1.2.840.113549.1.5.12";
		private const string HMAC_SHA1 = "1.2.840.113549.2.7";
		private const string HMAC_SHA256 = "1.2.840.113549.2.9";
		private const string HMAC_SHA384 = "1.2.840.113549.2.10";
		private const string HMAC_SHA512 = "1.2.840.113549.2.11";
		private const string AES128_CBC = "2.16.840.1.101.3.4.1.2";
		private const string AES192_CBC = "2.16.840.1.101.3.4.1.22";
		private const string AES256_CBC = "2.16.840.1.101.3.4.1.42";
		private const string TRIPLE_DES_CBC = "1.2.840.113549.3.7";
		private const string PBES1_MD5_DES = "1.2.840.113549.1.5.3";
		private const string PBES1_SHA1_DES = "1.2.840.113549.1.5.10";
		private const string PKCS12_3DES_3KEY = "1.2.840.113549.1.12.1.3";
		private const string PKCS12_3DES_2KEY = "1.2.840.113549.1.12.1.4";

		public string AlgorithmId { get; } = algorithm;				//OID algorytmu
		public byte[]? AlgorithmParameters { get; } = parameters;	//parametry algorytmu (DER), np. krzywa
		public byte[] PrivateKeyBytes { get; } = key;				//klucz w formacie właściwym dla algorytmu (DER)

		//PrivateKeyInfo: SEQUENCE { wersja, SEQUENCE { algorytm, parametry }, OCTET STRING klucz, ... }
		public static Pkcs8PrivateKeyInfo Decode(byte[] source) => KeyFormats.Read(source, sequence =>
		{
			sequence.ReadInteger();
			var algorithm = sequence.ReadSequence();
			return new Pkcs8PrivateKeyInfo(algorithm.ReadObjectIdentifier(), algorithm.HasData ? algorithm.ReadEncodedValue().ToArray() : null, 
											sequence.ReadOctetString());
		});

		public byte[] Encode()
		{
			var writer = new AsnWriter(AsnEncodingRules.DER);
			using (writer.PushSequence())
			{
				writer.WriteInteger(0);
				using (writer.PushSequence())
				{
					writer.WriteObjectIdentifier(AlgorithmId);
					if (AlgorithmParameters != null) writer.WriteEncodedValue(AlgorithmParameters);
				}
				writer.WriteOctetString(PrivateKeyBytes);
			}
			return writer.Encode();
		}

		//Szyfruje hasłem: PBES2, HMAC SHA-256, AES-256
		public byte[] Encrypt(string password, int iterations)
		{
			const int SALT_SIZE = 16;
			var salt = new byte[SALT_SIZE];
			using (var random = RandomNumberGenerator.Create()) random.GetBytes(salt);
			using var aes = Aes.Create(); //domyślnie CBC i PKCS7. Losowy IV
			using (var kdf = new Rfc2898DeriveBytes(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256))
				aes.Key = kdf.GetBytes(32);

			var writer = new AsnWriter(AsnEncodingRules.DER);
			using (writer.PushSequence())
			{
				using (writer.PushSequence())
				{
					writer.WriteObjectIdentifier(PBES2);
					using (writer.PushSequence())
					{
						using (writer.PushSequence())
						{
							writer.WriteObjectIdentifier(PBKDF2);
							using (writer.PushSequence())
							{
								writer.WriteOctetString(salt);
								writer.WriteInteger(iterations);
								using (writer.PushSequence())
								{
									writer.WriteObjectIdentifier(HMAC_SHA256);
									writer.WriteNull();
								}
							}
						}
						using (writer.PushSequence())
						{
							writer.WriteObjectIdentifier(AES256_CBC);
							writer.WriteOctetString(aes.IV);
						}
					}
				}
				writer.WriteOctetString(Transform(aes.CreateEncryptor(), Encode()));
			}
			return writer.Encode();
		}

		//EncryptedPrivateKeyInfo: SEQUENCE { SEQUENCE { algorytm, parametry }, OCTET STRING dane }
		public static Pkcs8PrivateKeyInfo DecryptAndDecode(string password, byte[] source)
		{
			var (cipher, data) = KeyFormats.Read(source, sequence =>
			{
				var algorithm = sequence.ReadSequence();
				return (CreateCipher(algorithm.ReadObjectIdentifier(), algorithm.ReadSequence(), password), sequence.ReadOctetString());
			});
			using (cipher)
			{
				try { return Decode(Transform(cipher.CreateDecryptor(), data)); }
				catch (CryptographicException ex) //złe dopełnienie, albo "śmieci" zamiast klucza
				{
					throw new CryptographicException("The EncryptedPrivateKeyInfo structure was decoded but was not successfully interpreted, the password may be incorrect.", ex);
				}
			}
		}

		private static byte[] Transform(ICryptoTransform transform, byte[] data)
		{
			using (transform) return transform.TransformFinalBlock(data, 0, data.Length);
		}

		//Zwraca algorytm szyfrowania z kluczem i IV, wyznaczonymi z hasła
		private static SymmetricAlgorithm CreateCipher(string oid, AsnReader parameters, string password)
		{
			if (oid == PBES2) return CreatePbes2Cipher(parameters, password);

			var salt = parameters.ReadOctetString();
			var iterations = ReadIterations(parameters);
			switch (oid)
			{
				case PBES1_MD5_DES:
				case PBES1_SHA1_DES:
					using (HashAlgorithm hash = oid == PBES1_MD5_DES ? MD5.Create() : SHA1.Create())
					{
						var bytes = Encoding.UTF8.GetBytes(password).Concat(salt).ToArray();
						for (int i = 0; i < iterations; i++) bytes = hash.ComputeHash(bytes);
						return Create(DES.Create(), bytes.AsSpan(0, 8).ToArray(), bytes.AsSpan(8, 8).ToArray());
					}
				case PKCS12_3DES_3KEY:
				case PKCS12_3DES_2KEY:
					var key = DerivePkcs12(password, salt, iterations, 1, oid == PKCS12_3DES_3KEY ? 24 : 16);
					return Create(TripleDES.Create(), key, DerivePkcs12(password, salt, iterations, 2, 8));
				default:
					throw new CryptographicException($"Unsupported encryption algorithm of the private key ({oid})");
			}
		}

		private static SymmetricAlgorithm CreatePbes2Cipher(AsnReader parameters, string password)
		{
			var kdf = parameters.ReadSequence();
			var oid = kdf.ReadObjectIdentifier();
			if (oid != PBKDF2) throw new CryptographicException($"Unsupported key derivation function of the private key ({oid})");
			var pbkdf2 = kdf.ReadSequence();
			var salt = pbkdf2.ReadOctetString();
			var iterations = ReadIterations(pbkdf2);
			if (pbkdf2.HasData && pbkdf2.PeekTag().HasSameClassAndValue(Asn1Tag.Integer)) pbkdf2.ReadInteger(); //długość klucza: wynika z algorytmu
			var prf = pbkdf2.HasData ? pbkdf2.ReadSequence().ReadObjectIdentifier() : HMAC_SHA1;
			var hash = prf switch
			{
				HMAC_SHA1 => HashAlgorithmName.SHA1,
				HMAC_SHA256 => HashAlgorithmName.SHA256,
				HMAC_SHA384 => HashAlgorithmName.SHA384,
				HMAC_SHA512 => HashAlgorithmName.SHA512,
				_ => throw new CryptographicException($"Unsupported hash function of the private key ({prf})")
			};

			var encryption = parameters.ReadSequence();
			oid = encryption.ReadObjectIdentifier();
			var iv = encryption.ReadOctetString();
			var size = oid switch
			{
				AES128_CBC => 16,
				AES192_CBC or TRIPLE_DES_CBC => 24,
				AES256_CBC => 32,
				_ => throw new CryptographicException($"Unsupported encryption algorithm of the private key ({oid})")
			};
			using var derive = new Rfc2898DeriveBytes(Encoding.UTF8.GetBytes(password), salt, iterations, hash);
			return Create(oid == TRIPLE_DES_CBC ? TripleDES.Create() : Aes.Create(), derive.GetBytes(size), iv);
		}

		private static SymmetricAlgorithm Create(SymmetricAlgorithm algorithm, byte[] key, byte[] iv)
		{
			algorithm.Mode = CipherMode.CBC;
			algorithm.Padding = PaddingMode.PKCS7;
			algorithm.Key = key;
			algorithm.IV = iv;
			return algorithm;
		}

		private static int ReadIterations(AsnReader reader)
		{
			return reader.TryReadInt32(out int result) && result is > 0 and <= MAX_ITERATIONS ? result
				: throw new CryptographicException("Unsupported number of iterations in the encrypted private key");
		}

		//Wyznacza klucz lub IV z hasła, wg PKCS#12 (RFC 7292, dodatek B.2) z funkcją SHA-1
		//Argumenty:
		//	id:		1: klucz, 2: IV
		//	size:	liczba potrzebnych bajtów
		private static byte[] DerivePkcs12(string password, byte[] salt, int iterations, byte id, int size)
		{
			const int BLOCK = 64;
			using var sha = SHA1.Create();
			var diversifier = Enumerable.Repeat(id, BLOCK);
			var input = Fill(salt).Concat(Fill(Encoding.BigEndianUnicode.GetBytes(password + '\0'))).ToArray();
			var result = new List<byte>();
			while (true)
			{
				var hash = diversifier.Concat(input).ToArray();
				for (int i = 0; i < iterations; i++) hash = sha.ComputeHash(hash);
				result.AddRange(hash);
				if (result.Count >= size) return [.. result.Take(size)];

				//Do każdego bloku <input> dodaj liczbę (B + 1), gdzie B to powtórzony <hash>:
				var b = Fill(hash);
				for (int start = 0; start < input.Length; start += BLOCK)
				{
					int carry = 1;
					for (int i = BLOCK - 1; i >= 0; i--)
					{
						carry += input[start + i] + b[i];
						input[start + i] = (byte)carry;
						carry >>= 8;
					}
				}
			}

			//Powtarza bajty aż do zapełnienia całkowitej liczby bloków
			static byte[] Fill(byte[] bytes)
			{
				var filled = new byte[(bytes.Length + BLOCK - 1) / BLOCK * BLOCK];
				for (int i = 0; i < filled.Length; i++) filled[i] = bytes[i % bytes.Length];
				return filled;
			}
		}
	}
}
