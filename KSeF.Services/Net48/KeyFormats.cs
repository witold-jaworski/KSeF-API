using System.Formats.Asn1;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace KSeF.Services.Net48
{
	//Pomocnicza dla PemLoader: zamiana kluczy prywatnych RSA i EC z formatów binarnych (DER) na parametry klas .NET i odwrotnie
	internal static class KeyFormats
	{
		private static readonly Asn1Tag _curveTag = new(TagClass.ContextSpecific, 0, true);
		private static readonly Asn1Tag _publicKeyTag = new(TagClass.ContextSpecific, 1, true);
		private const byte UNCOMPRESSED = 4; //pierwszy bajt klucza publicznego EC, po którym następują X i Y

		public static readonly byte[] DerNull = [5, 0]; //parametry algorytmu RSA w PKCS#8

		//Krzywe eliptyczne: OID, nazwy używane przez Windows, długość współrzędnej w bajtach
		private static readonly (string Oid, string[] Names, int Size)[] _curves = [
			("1.2.840.10045.3.1.7", ["nistP256", "ECDSA_P256"], 32),
			("1.3.132.0.34", ["nistP384", "ECDSA_P384"], 48),
			("1.3.132.0.35", ["nistP521", "ECDSA_P521"], 66)
		];

		private static (string Oid, string[] Names, int Size) Identify(ECCurve curve)
		{
			var known = _curves.FirstOrDefault(c => c.Oid == curve.Oid?.Value || c.Names.Contains(curve.Oid?.FriendlyName, StringComparer.OrdinalIgnoreCase));
			return known.Oid != null ? known : throw new CryptographicException($"Unsupported elliptic curve '{curve.Oid?.Value ?? curve.Oid?.FriendlyName}'");
		}

		//--- RSA (PKCS#1): SEQUENCE { version, n, e, d, p, q, dp, dq, qInv }

		public static RSAParameters ReadRSAPrivateKey(byte[] der) => Read(der, sequence =>
		{
			if (sequence.ReadInteger() != 0) throw new CryptographicException("Unsupported version of the RSA private key");
			var n = sequence.ReadInteger();
			int size = ToBytes(n).Length, half = (size + 1) / 2;
			return new RSAParameters
			{
				Modulus = ToBytes(n, size),
				Exponent = ToBytes(sequence.ReadInteger()),
				D = ToBytes(sequence.ReadInteger(), size),
				P = ToBytes(sequence.ReadInteger(), half),
				Q = ToBytes(sequence.ReadInteger(), half),
				DP = ToBytes(sequence.ReadInteger(), half),
				DQ = ToBytes(sequence.ReadInteger(), half),
				InverseQ = ToBytes(sequence.ReadInteger(), half)
			};
		});

		public static byte[] WriteRSAPrivateKey(RSAParameters key)
		{
			var writer = new AsnWriter(AsnEncodingRules.DER);
			using (writer.PushSequence())
			{
				writer.WriteInteger(0);
				foreach (var number in new[] { key.Modulus, key.Exponent, key.D, key.P, key.Q, key.DP, key.DQ, key.InverseQ })
					writer.WriteInteger(FromBytes(number!));
			}
			return writer.Encode();
		}

		//--- EC (SEC1): SEQUENCE { version, d, [0] krzywa (opcjonalna), [1] klucz publiczny (opcjonalny) }

		//Argumenty:
		//	curve:	krzywa podana poza kluczem (w PKCS#8), albo null
		public static ECParameters ReadECPrivateKey(byte[] der, ECCurve? curve) => Read(der, sequence =>
		{
			if (sequence.ReadInteger() != 1) throw new CryptographicException("Unsupported version of the EC private key");
			var d = sequence.ReadOctetString();
			byte[]? point = null;
			if (sequence.HasData && sequence.PeekTag().HasSameClassAndValue(_curveTag))
			{
				var oid = sequence.ReadSequence(_curveTag).ReadObjectIdentifier();
				curve ??= ECCurve.CreateFromValue(oid);
			}
			if (sequence.HasData && sequence.PeekTag().HasSameClassAndValue(_publicKeyTag))
				point = sequence.ReadSequence(_publicKeyTag).ReadBitString(out _);

			var known = Identify(curve ?? throw new CryptographicException("The EC private key does not specify its curve"));
			var result = new ECParameters() { Curve = ECCurve.CreateFromValue(known.Oid), D = Resize(d, known.Size) };
			if (point != null)
			{
				if (point.Length != 1 + 2 * known.Size || point[0] != UNCOMPRESSED)
					throw new CryptographicException("Unsupported format of the EC public key");
				result.Q = new ECPoint() { X = point.AsSpan(1, known.Size).ToArray(), Y = point.AsSpan(1 + known.Size).ToArray() };
			}
			return result;
		});

		//Argumenty:
		//	withCurve:	czy zapisać krzywą (w PKCS#8 jest podana poza kluczem)
		public static byte[] WriteECPrivateKey(ECParameters key, bool withCurve)
		{
			var size = Identify(key.Curve).Size;
			var writer = new AsnWriter(AsnEncodingRules.DER);
			using (writer.PushSequence())
			{
				writer.WriteInteger(1);
				writer.WriteOctetString(Resize(key.D!, size));
				if (withCurve)
					using (writer.PushSequence(_curveTag)) writer.WriteEncodedValue(WriteCurve(key.Curve));
				using (writer.PushSequence(_publicKeyTag))
					writer.WriteBitString([UNCOMPRESSED, .. Resize(key.Q.X!, size), .. Resize(key.Q.Y!, size)]);
			}
			return writer.Encode();
		}

		//Krzywa zapisana jako parametr algorytmu w PKCS#8
		public static ECCurve ReadCurve(byte[]? parameters)
		{
			try
			{
				return ECCurve.CreateFromValue(new AsnReader(parameters ?? [], AsnEncodingRules.DER).ReadObjectIdentifier());
			}
			catch (AsnContentException ex) { throw new CryptographicException("Unsupported parameters of the EC private key", ex); }
		}

		public static byte[] WriteCurve(ECCurve curve)
		{
			var writer = new AsnWriter(AsnEncodingRules.DER);
			writer.WriteObjectIdentifier(Identify(curve).Oid);
			return writer.Encode();
		}

		//Tworzy klucz ECDSA. Gdy w parametrach brakuje części publicznej (Q), oblicza ją Windows podczas importu PKCS#8
		public static ECDsa CreateECDsa(ECParameters parameters)
		{
			var result = new ECDsaCng();
			if (parameters.Q.X != null)
			{
				result.ImportParameters(parameters);
				return result;
			}

			var writer = new AsnWriter(AsnEncodingRules.DER);
			using (writer.PushSequence())
			{
				writer.WriteInteger(1);
				writer.WriteOctetString(parameters.D!);
			}
			var pkcs8 = new Pkcs8PrivateKeyInfo("1.2.840.10045.2.1", WriteCurve(parameters.Curve), writer.Encode());
			using var key = CngKey.Import(pkcs8.Encode(), CngKeyBlobFormat.Pkcs8PrivateBlob);
			key.SetProperty(new CngProperty("Export Policy", BitConverter.GetBytes((int)CngExportPolicies.AllowPlaintextExport), CngPropertyOptions.None));
			using var imported = new ECDsaCng(key);
			parameters.Q = imported.ExportParameters(true).Q;
			result.ImportParameters(parameters);
			return result;
		}

		//--- Eksport kluczy ---

		public static RSAParameters Export(RSA key)
			=> NeedsEncryptedExport((key as RSACng)?.Key, out var cng) ? ReadRSAPrivateKey(ExportEncrypted(cng!).PrivateKeyBytes) 
																		: key.ExportParameters(true);

		public static ECParameters Export(ECDsa key)
		{
			if (!NeedsEncryptedExport((key as ECDsaCng)?.Key, out var cng)) return key.ExportParameters(true);
			var pkcs8 = ExportEncrypted(cng!);
			var result = ReadECPrivateKey(pkcs8.PrivateKeyBytes, ReadCurve(pkcs8.AlgorithmParameters));
			result.Q = key.ExportParameters(false).Q;
			return result;
		}

		//Klucze wczytane z plików PFX zazwyczaj wolno wyeksportować tylko w postaci zaszyfrowanej
		private static bool NeedsEncryptedExport(CngKey? key, out CngKey? cng)
		{
			cng = key;
			return key != null && (key.ExportPolicy & CngExportPolicies.AllowPlaintextExport) == 0 && (key.ExportPolicy & CngExportPolicies.AllowExport) != 0;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct NCryptBuffer { public int size; public int type; public IntPtr data; }
		[StructLayout(LayoutKind.Sequential)]
		private struct NCryptBufferDesc { public int version; public int count; public IntPtr buffers; }

		[DllImport("ncrypt.dll", CharSet = CharSet.Unicode)]
		private static extern int NCryptExportKey(SafeNCryptKeyHandle key, IntPtr exportKey, string blobType, ref NCryptBufferDesc parameters,
													byte[]? output, int outputSize, out int resultSize, int flags);

		//Eksportuje klucz zaszyfrowany jednorazowym hasłem i od razu go odszyfrowuje (tak samo robi to .NET 9)
		private static unsafe Pkcs8PrivateKeyInfo ExportEncrypted(CngKey key)
		{
			const int ALG_OID = 41, ALG_PARAM = 42, SECRET = 46; //NCRYPTBUFFER_PKCS_*
			const int SALT_SIZE = 8, ITERATIONS = 1;

			var pwd = Guid.NewGuid().ToString("N");
			var secret = Encoding.Unicode.GetBytes(pwd + '\0');
			var oid = Encoding.ASCII.GetBytes("1.2.840.113549.1.12.1.3\0"); //pbeWithSHA1And3-KeyTripleDES-CBC
			//Struktura CRYPT_PKCS12_PBE_PARAMS, a po niej salt:
			byte[] pbe = [.. BitConverter.GetBytes(ITERATIONS), .. BitConverter.GetBytes(SALT_SIZE), .. Guid.NewGuid().ToByteArray().Take(SALT_SIZE)];

			fixed (byte* pSecret = secret, pOid = oid, pPbe = pbe)
			{
				var buffers = stackalloc NCryptBuffer[3];
				buffers[0] = new() { type = SECRET, size = secret.Length, data = (IntPtr)pSecret };
				buffers[1] = new() { type = ALG_OID, size = oid.Length, data = (IntPtr)pOid };
				buffers[2] = new() { type = ALG_PARAM, size = pbe.Length, data = (IntPtr)pPbe };
				var parameters = new NCryptBufferDesc() { count = 3, buffers = (IntPtr)buffers };

				using var handle = key.Handle;
				Check(NCryptExportKey(handle, IntPtr.Zero, "PKCS8_PRIVATEKEY", ref parameters, null, 0, out int size, 0));
				var result = new byte[size];
				Check(NCryptExportKey(handle, IntPtr.Zero, "PKCS8_PRIVATEKEY", ref parameters, result, size, out size, 0));
				return Pkcs8PrivateKeyInfo.DecryptAndDecode(pwd, result.AsSpan(0, size).ToArray());
			}

			static void Check(int status) { if (status != 0) throw new CryptographicException(status); }
		}

		//--- Metody pomocnicze ---

		//Odczytuje sekwencję ASN.1. Błędy danych zgłasza jako CryptographicException
		public static T Read<T>(byte[] der, Func<AsnReader, T> read)
		{
			try { return read(new AsnReader(der, AsnEncodingRules.BER).ReadSequence()); }
			catch (AsnContentException ex) { throw new CryptographicException("ASN1 corrupted data.", ex); }
		}

		//Liczba nieujemna jako bajty big-endian, z zerami na początku do podanej długości (0: bez dopełnienia)
		private static byte[] ToBytes(BigInteger number, int size = 0)
		{
			var bytes = number.ToByteArray().Reverse().SkipWhile(b => b == 0).ToArray();
			return size == 0 ? bytes : Resize(bytes, size);
		}

		private static BigInteger FromBytes(byte[] bytes) => new(bytes.Reverse().Concat(new byte[] { 0 }).ToArray());

		//Zmienia długość liczby big-endian: dodaje lub usuwa zera na jej początku
		private static byte[] Resize(byte[] bytes, int size)
		{
			if (bytes.Length == size) return bytes;
			var digits = bytes.SkipWhile(b => b == 0).ToArray();
			if (digits.Length > size) throw new CryptographicException("ASN1 corrupted data.");
			return [.. new byte[size - digits.Length], .. digits];
		}
	}
}
