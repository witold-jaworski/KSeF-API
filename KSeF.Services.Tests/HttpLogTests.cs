using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KSeF.Services.Tests
{
	//Testy szczegółowego dziennika żądań HTTP (klasa HttpRequestsObserver, poziom Trace).
	//Nie łączą się z KSeF: program dostaje adres lokalnego serwera, który udaje KSeF i odpowiada powoli, w porcjach
	//(tak jak serwer KSeF, który nie podaje Content-Length, tylko wysyła dane z Transfer-Encoding: chunked).
	public class HttpLogTests
	{
		private const int INVOICES = 100;		//tyle faktur na stronie: daje odpowiedź dłuższą niż 8 KB (limit wpisu w dzienniku)
		private const int CHUNKS = 10;			//na tyle porcji serwer dzieli odpowiedź...
		private const int CHUNK_DELAY = 200;	//...i tyle ms czeka przed każdą z nich: razem dłużej, niż dawny timeout buforowania (500 ms)

		//Błąd z dziennika Connectora (2026-12-21): odpowiedź odczytywana dłużej niż 500 ms była tracona,
		//a KSeF.Services zwracał "The stream was already consumed". Teraz ma dotrzeć cała, a dziennik zawierać:
		//	- dla długiej odpowiedzi: tylko informację o jej długości;
		//	- dla krótkiej: jej treść.
		[Fact]
		public async Task SlowResponseWithTraceLog()
		{
			//Program nie pobierze kluczy publicznych z udawanego serwera, więc muszą już być na dysku
			Assert.True(File.Exists(Path.Combine(TestSettings.CertsFolder, "PublicCertificates.json")),
								"Missing KSeF public keys: run any other test (e.g. Authenticate) first");

			var logsFolder = Path.Combine(TestSettings.LogsFolder, "http-trace");
			if (Directory.Exists(logsFolder)) Directory.Delete(logsFolder, true);
			Directory.CreateDirectory(logsFolder);

			using var server = new SlowHttpServer();
			await using (var client = await ServicesClient.StartAsync(server.Url,
														"--LogsFolder", logsFolder,
														"--Logging:LogLevel:KSeF.Services.HttpRequestsObserver", "Trace"))
			{
				server.Invoices = INVOICES;
				var page = await GetPageAsync(client);
				Assert.Equal(INVOICES, page.GetProperty("invoices").GetArrayLength());
				Assert.Equal(KsefNumber(INVOICES), page.GetProperty("invoices")[INVOICES - 1].GetProperty("ksefNumber").GetString());

				server.Invoices = 1;
				page = await GetPageAsync(client);
				Assert.Equal(KsefNumber(1), page.GetProperty("invoices")[0].GetProperty("ksefNumber").GetString());
			}
			Assert.Equal(2, server.Requests);

			//Sprawdzamy tylko wpisy HttpRequestsObserver (Worker zapisuje rezultat odesłany Klientowi w całości, bez limitu długości)
			var log = string.Concat(Regex.Split(string.Concat(Directory.GetFiles(logsFolder).Select(File.ReadAllText)),
													@"^(?=(?:Trace|Debug|Info|Warning|Error|Critical)\t)", RegexOptions.Multiline)
											.Where(entry => entry.Contains("<KSeF.Services.HttpRequestsObserver>")));
			Assert.Contains("Received HTTP response", log);
			Assert.DoesNotContain("cannot buffer", log);
			Assert.DoesNotContain(KsefNumber(INVOICES), log);	//długa odpowiedź nie trafiła do dziennika...
			Assert.Contains("is not logged", log);				//...tylko informacja o niej
			Assert.Contains(KsefNumber(1), log);				//krótka - tak
		}

		private static async Task<JsonElement> GetPageAsync(ServicesClient client)
		{
			var to = DateTimeOffset.UtcNow;
			return await client.SendAsync("ListSubjectInvoices", new
			{
				filters = new { subjectType = "Subject2", dateRange = new { dateType = "PermanentStorage", from = to.AddDays(-1), to } },
				pageOffset = 0,
				pageSize = 250,
				accessToken = "not-a-real-token" //udawany serwer go nie sprawdza
			});
		}

		private static string KsefNumber(int i) => $"9999999999-20261221-{i:X12}-00";

		//Udawany serwer KSeF: na każde żądanie HTTP odpowiada stroną listy faktur, wysyłaną powoli w porcjach.
		//Obsługuje połączenia "keep-alive" (HttpClient wysyła kolejne żądania tym samym połączeniem).
		private sealed class SlowHttpServer : IDisposable
		{
			private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
			private readonly CancellationTokenSource _stop = new();
			private int _requests;

			public string Url { get; }
			public int Invoices { get; set; } = 1; //liczba faktur w następnej odpowiedzi
			public int Requests => _requests;

			public SlowHttpServer()
			{
				_listener.Start();
				Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
				_ = AcceptAsync();
			}

			private async Task AcceptAsync()
			{
				try
				{
					while (true)
					{
						var tcp = await _listener.AcceptTcpClientAsync(_stop.Token);
						_ = ServeAsync(tcp);
					}
				}
				catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { }
			}

			private async Task ServeAsync(TcpClient tcp)
			{
				using (tcp)
				{
					try
					{
						var stream = tcp.GetStream();
						while (await ReadRequestAsync(stream))
						{
							Interlocked.Increment(ref _requests);
							await SendPageAsync(stream);
						}
					}
					catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
				}
			}

			//Odczytuje nagłówki i treść żądania. Zwraca false, gdy klient zamknął połączenie
			private async Task<bool> ReadRequestAsync(NetworkStream stream)
			{
				var headers = new List<byte>();
				var one = new byte[1];
				while (headers.Count < 4 || !(headers[^4] == '\r' && headers[^3] == '\n' && headers[^2] == '\r' && headers[^1] == '\n'))
				{
					if (await stream.ReadAsync(one, _stop.Token) == 0) return false;
					headers.Add(one[0]);
				}
				var length = Encoding.ASCII.GetString([.. headers]).Split("\r\n")
									.Where(h => h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
									.Select(h => int.Parse(h["Content-Length:".Length..].Trim())).FirstOrDefault();
				if (length > 0) await stream.ReadExactlyAsync(new byte[length], _stop.Token);
				return true;
			}

			private async Task SendPageAsync(NetworkStream stream)
			{
				var invoices = Enumerable.Range(1, Invoices).Select(i => new
				{
					ksefNumber = KsefNumber(i),
					invoiceNumber = $"FV/{i}/2026",
					issueDate = "2026-12-21",
					currency = "PLN"
				});
				var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
				{
					hasMore = false,
					isTruncated = false,
					permanentStorageHwmDate = DateTimeOffset.UtcNow,
					invoices
				}));

				await Write("HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nTransfer-Encoding: chunked\r\n\r\n");
				var size = (body.Length + CHUNKS - 1) / CHUNKS;
				for (int offset = 0; offset < body.Length; offset += size)
				{
					await Task.Delay(CHUNK_DELAY, _stop.Token);
					var count = Math.Min(size, body.Length - offset);
					await Write($"{count:X}\r\n");
					await stream.WriteAsync(body.AsMemory(offset, count), _stop.Token);
					await Write("\r\n");
				}
				await Write("0\r\n\r\n");

				async Task Write(string text) => await stream.WriteAsync(Encoding.ASCII.GetBytes(text), _stop.Token);
			}

			public void Dispose()
			{
				_stop.Cancel();
				_listener.Stop();
				_stop.Dispose();
			}
		}
	}
}
