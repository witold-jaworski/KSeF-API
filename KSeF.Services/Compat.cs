using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace KSeF.Services
{
	//Statyczne metody .NET, których nie ma w .NET Framework 4.8. Wariant net9.0 wywołuje oryginały, a net48 - ich odpowiedniki.
	//(Metody i typy, które dało się dodać do net48 bez zmian w pozostałym kodzie, są w folderze Net48)
	internal static class Compat
	{
		//Symbol środowiska .NET, dla którego skompilowano program (wyświetlany w konsoli podczas startu)
#if NETFRAMEWORK
		public const string TARGET_NAME = "net48";
#elif NET9_0
		public const string TARGET_NAME = "net9.0";
#else
#error Dopisz tu symbol nowego środowiska .NET
#endif

		//ArgumentNullException.ThrowIfNull()
		public static void ThrowIfNull(object? argument, [CallerArgumentExpression(nameof(argument))] string? name = null)
		{
#if NETFRAMEWORK
			if (argument == null) throw new ArgumentNullException(name);
#else
			ArgumentNullException.ThrowIfNull(argument, name);
#endif
		}

		//Path.Exists(): czy istnieje taki plik lub folder?
		public static bool PathExists(string? path)
		{
#if NETFRAMEWORK
			return File.Exists(path) || Directory.Exists(path);
#else
			return Path.Exists(path);
#endif
		}

		//SHA256.HashData()
		public static byte[] Sha256(byte[] data)
		{
#if NETFRAMEWORK
			using var sha = SHA256.Create();
			return sha.ComputeHash(data);
#else
			return SHA256.HashData(data);
#endif
		}

		//X509Certificate2.CreateFromPem(): sam certyfikat
		public static X509Certificate2 CertificateFromPem(string certPem)
		{
#if NETFRAMEWORK
			return Net48.PemLoader.Load(certPem);
#else
			return X509Certificate2.CreateFromPem(certPem);
#endif
		}

		//X509Certificate2.CreateFromPem(), .CreateFromEncryptedPem(): certyfikat z kluczem prywatnym
		//Argumenty:
		//	pwd:	hasło klucza. Pusty tekst: klucz nie jest zaszyfrowany
		public static X509Certificate2 CertificateFromPem(string certPem, string keyPem, string pwd)
		{
#if NETFRAMEWORK
			return Net48.PemLoader.Load(certPem, keyPem, pwd);
#else
			return pwd.Length == 0 ? X509Certificate2.CreateFromPem(certPem, keyPem)
								   : X509Certificate2.CreateFromEncryptedPem(certPem, keyPem, pwd);
#endif
		}

		//Liczba zmiennoprzecinkowa z danych Klienta, do ponownego zapisania w JSON.
		//W .NET Framework System.Text.Json zapisuje double z 17 cyframi (0.1 jako 0.10000000000000001), dlatego zamieniam ją tam 
		//na decimal o wartości takiej, jaką pokazuje najkrótszy zapis tej liczby. Tak samo zapisze ją .NET 9.
		public static object JsonDouble(double value)
		{
#if NETFRAMEWORK
			var invariant = System.Globalization.CultureInfo.InvariantCulture;
			return decimal.TryParse(value.ToString("R", invariant), System.Globalization.NumberStyles.Float, invariant, out var result)
					&& (double)result == value ? result : value;
#else
			return value;
#endif
		}

		//NamedPipeServerStream.WaitForConnectionAsync(): czeka na Klienta, dopóki nie zostanie anulowany <cancel>
		//(oryginał z .NET Framework nie przerywa czekania na potoku utworzonym z PipeOptions.None)
		public static Task WaitForConnectionAsync(System.IO.Pipes.NamedPipeServerStream pipe, CancellationToken cancel)
		{
#if NETFRAMEWORK
			return Net48.SyncIo.WaitForConnectionAsync(pipe, cancel);
#else
			return pipe.WaitForConnectionAsync(cancel);
#endif
		}

		//new HttpClient(). W net48 klient utworzony bez IHttpClientFactory musi jawnie dostać HttpCompatHandler
		public static HttpClient CreateHttpClient()
		{
#if NETFRAMEWORK
			return new HttpClient(new Net48.HttpCompatHandler() { InnerHandler = new HttpClientHandler() });
#else
			return new HttpClient();
#endif
		}
	}
}
