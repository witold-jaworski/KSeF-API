using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace KSeF.Services.Tests
{
	//Testy żądań, których przebiegu nie da się wymusić na serwerze KSeF TEST (formaty paczek, wydawanie certyfikatów).
	//Nie łączą się z KSeF: program dostaje adres lokalnego serwera, który zwraca przygotowane odpowiedzi.
	public class FakeServerTests
	{
		private const string LONG_NAME = "9999999999-20261221-0123456789AB-CD-bardzo-długa-nazwa-pliku-która-nie-mieści-się-w-stu-bajtach-nagłówka-TAR-żółć.xml";

		//Paczka faktur w każdym z formatów archiwum, podzielona na dwie części
		[Theory]
		[InlineData("Zip")]
		[InlineData("Pax")]
		[InlineData("Gnu")]
		[InlineData("Ustar")]
		public async Task DownloadInvoices(string format)
		{
			var folder = Path.Combine(TestSettings.DataFolder, "packages", format);
			if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
			Directory.CreateDirectory(folder);

			var name = format == "Ustar" ? "faktura 2.xml" : LONG_NAME;
			var files = new Dictionary<string, string>
			{
				["1.xml"] = "<?xml version=\"1.0\"?><Faktura>Zażółć</Faktura>",
				["folder/" + name] = "<Faktura>" + new string('ż', 5000) + "</Faktura>", //więcej niż jeden blok TAR
				["pusty.txt"] = "",
				["_metadata.json"] = """{"invoices":[{"ksefNumber":"K-1","invoiceNumber":"FV/1","netAmount":0.1},{"ksefNumber":"K-2","invoiceNumber":"FV/2"}]}"""
			};
			var archive = format == "Zip" ? CreateZip(files) : CreateTarGz(files, Enum.Parse<TarEntryFormat>(format));

			using var aes = Aes.Create();
			var half = archive.Length / 2;
			using var server = new FakeServer(request => new(aes.EncryptCbc(request.Path == "/part1" ? archive[..half] : archive[half..], aes.IV), "application/octet-stream"));
			await using var client = await ServicesClient.StartAsync(server.Url);
			var result = await client.SendAsync("DownloadInvoices", new
			{
				dstFolder = folder,
				encryption = new { base64Key = Convert.ToBase64String(aes.Key), base64Mix = Convert.ToBase64String(aes.IV) },
				package = new
				{
					invoiceCount = 2,
					isTruncated = true,
					parts = new[] { new { ordinalNumber = 2, method = "GET", url = server.Url + "/part2" }, new { ordinalNumber = 1, method = "GET", url = server.Url + "/part1" } }
				}
			});

			Assert.True(result.GetProperty("isTruncated").GetBoolean());
			Assert.Equal(["K-1", "K-2"], result.GetProperty("invoices").EnumerateArray().Select(i => i.GetProperty("ksefNumber").GetString()));
			Assert.Equal(2, Directory.GetFiles(folder).Length);
			Assert.Equal(files["1.xml"], File.ReadAllText(Path.Combine(folder, "1.xml")));
			Assert.Equal(files["folder/" + name], File.ReadAllText(Path.Combine(folder, name)));
		}

		//Połączenie certyfikatu wydanego przez KSeF z kluczem prywatnym
		[Theory]
		[InlineData("Rsa", ".pem")]
		[InlineData("Rsa", ".pfx")]
		[InlineData("ECDsa", ".pem")]
		[InlineData("ECDsa", ".p12")]
		public async Task CompleteCertificate(string encryption, string extension)
		{
			using var rsa = RSA.Create(2048);
			using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			var request = encryption == "Rsa" ? new CertificateRequest("CN=Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
											  : new CertificateRequest("CN=Test", ecdsa, HashAlgorithmName.SHA256);
			using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));

			using var server = new FakeServer(_ => FakeResponse.Json(new
			{
				certificates = new[] { new { certificate = Convert.ToBase64String(certificate.RawData), certificateName = "Test", certificateSerialNumber = certificate.SerialNumber, certificateType = "Authentication" } }
			}));
			var saveTo = Path.Combine(Directory.CreateDirectory(Path.Combine(TestSettings.DataFolder, "packages")).FullName, "ksef-" + encryption + extension);
			await using var client = await ServicesClient.StartAsync(server.Url);
			var result = await client.SendAsync("CompleteKSeFCertificate", new
			{
				serialNumber = certificate.SerialNumber,
				encryption,
				base64Key = Convert.ToBase64String(encryption == "Rsa" ? rsa.ExportRSAPrivateKey() : ecdsa.ExportECPrivateKey()),
				saveTo,
				accessToken = "not-a-real-token"
			});

			using var returned = X509Certificate2.CreateFromPem(result.GetProperty("certificatePem").GetString(), result.GetProperty("certificatePem").GetString());
			using var saved = extension == ".pem" ? X509Certificate2.CreateFromPemFile(saveTo) : X509CertificateLoader.LoadPkcs12FromFile(saveTo, null);
			Assert.Equal(certificate.Thumbprint, returned.Thumbprint);
			Assert.Equal(certificate.Thumbprint, saved.Thumbprint);
			Assert.True(saved.HasPrivateKey);
		}

		//Żądanie przekazywane wprost do API: treść ma dotrzeć do serwera bez zniekształceń (m.in. liczby)
		[Fact]
		public async Task ForwardRequest()
		{
			FakeRequest? received = null;
			using var server = new FakeServer(request => { received = request; return FakeResponse.Json(new { text = "Zażółć" }); });
			await using var client = await ServicesClient.StartAsync(server.Url);
			var result = await client.SendAsync("/test/path?a=1&b=%C5%BC", new
			{
				method = "POST",
				body = "{'a': 0.1, 'b': 123.45, 'c': 1234567.89, 'd': 5, 'e': 12345678901, 'f': -0.07, 'text': 'Żółć ''x'' \"y\"', 'list': [true, null, {'g': 99.99}]}",
				accessToken = "not-a-real-token",
				headers = new Dictionary<string, string> { ["X-Test"] = "1" }
			});

			Assert.Equal("Zażółć", result.GetProperty("text").GetString());
			Assert.Equal("POST", received!.Method);
			Assert.Equal("/test/path?a=1&b=%C5%BC", received.Path);
			Assert.Equal("Bearer not-a-real-token", received.Headers["Authorization"]);
			Assert.Equal("1", received.Headers["X-Test"]);
			Assert.Equal("""{"a":0.1,"b":123.45,"c":1234567.89,"d":5,"e":12345678901,"f":-0.07,"text":"Żółć 'x' \u0022y\u0022","list":[true,null,{"g":99.99}]}""",
						 JsonSerializer.Serialize(JsonDocument.Parse(received.Body), _relaxed).Replace("\\\"", "\\u0022"));

			//Bez treści, inną metodą
			await client.SendAsync("/test/other", new { method = "DELETE", accessToken = "x" });
			Assert.Equal("DELETE", received.Method);
			Assert.Equal("", received.Body);
		}

		private static readonly JsonSerializerOptions _relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

		private static byte[] CreateZip(Dictionary<string, string> files)
		{
			using var result = new MemoryStream();
			using (var zip = new ZipArchive(result, ZipArchiveMode.Create))
				foreach (var (name, text) in files)
				{
					using var writer = new StreamWriter(zip.CreateEntry(name).Open());
					writer.Write(text);
				}
			return result.ToArray();
		}

		private static byte[] CreateTarGz(Dictionary<string, string> files, TarEntryFormat format)
		{
			using var result = new MemoryStream();
			using (var gzip = new GZipStream(result, CompressionMode.Compress))
			using (var tar = new TarWriter(gzip, format))
				foreach (var (name, text) in files)
				{
					if (name.StartsWith("folder/")) tar.WriteEntry(NewEntry(TarEntryType.Directory, "folder/"));
					var entry = NewEntry(TarEntryType.RegularFile, name);
					entry.DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text));
					tar.WriteEntry(entry);
				}
			return result.ToArray();

			TarEntry NewEntry(TarEntryType type, string name) => format switch
			{
				TarEntryFormat.Pax => new PaxTarEntry(type, name),
				TarEntryFormat.Gnu => new GnuTarEntry(type, name),
				_ => new UstarTarEntry(type, name)
			};
		}

		//--------------------------- Udawany serwer -----------------------------

		private record FakeRequest(string Method, string Path, Dictionary<string, string> Headers, string Body);

		private record FakeResponse(byte[] Content, string ContentType)
		{
			public static FakeResponse Json(object value) => new(JsonSerializer.SerializeToUtf8Bytes(value), "application/json; charset=utf-8");
		}

		//Prosty serwer HTTP: odpowiedź na każde żądanie przygotowuje podana funkcja. Po każdej odpowiedzi zamyka połączenie
		private sealed class FakeServer : IDisposable
		{
			private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
			private readonly Func<FakeRequest, FakeResponse> _respond;

			public string Url { get; }

			public FakeServer(Func<FakeRequest, FakeResponse> respond)
			{
				_respond = respond;
				_listener.Start();
				Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
				_ = AcceptAsync();
			}

			private async Task AcceptAsync()
			{
				try { while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync()); }
				catch (Exception ex) when (ex is ObjectDisposedException or SocketException) { }
			}

			private async Task ServeAsync(TcpClient tcp)
			{
				using (tcp)
				{
					var stream = tcp.GetStream();
					var start = (await ReadLineAsync(stream)).Split(' ');
					var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
					while (await ReadLineAsync(stream) is { Length: > 0 } line) headers[line.Split(':')[0]] = line[(line.IndexOf(':') + 1)..].Trim();
					var body = new byte[headers.TryGetValue("Content-Length", out var length) ? int.Parse(length) : 0];
					await stream.ReadExactlyAsync(body);

					var response = _respond(new(start[0], start[1], headers, Encoding.UTF8.GetString(body)));
					await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {response.ContentType}\r\nContent-Length: {response.Content.Length}\r\nConnection: close\r\n\r\n"));
					await stream.WriteAsync(response.Content);
				}
			}

			private static async Task<string> ReadLineAsync(NetworkStream stream)
			{
				var line = new List<byte>();
				var one = new byte[1];
				while (await stream.ReadAsync(one) > 0 && one[0] != '\n') line.Add(one[0]);
				return Encoding.ASCII.GetString([.. line]).TrimEnd('\r');
			}

			public void Dispose() => _listener.Stop();
		}
	}
}
