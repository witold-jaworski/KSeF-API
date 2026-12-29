using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace KSeF.Services.Tests
{
	//Błąd zwrócony przez KSeF.Services w strukturze "exception"
	public class ServicesException(string request, string type, string description)
		: Exception($"Request '{request}' failed with {type}: {description}")
	{
		public string InternalType { get; } = type; //nazwa klasy oryginalnego wyjątku
	}

	//Klient KSeF.Services: uruchamia program i wysyła do niego żądania przez potoki nazwane 
	//(tak samo, jak robią to programy użytkownika, np. w VBA).
	public sealed class ServicesClient : IAsyncDisposable
	{
		private static readonly TimeSpan START_TIMEOUT = TimeSpan.FromSeconds(60); //obejmuje pobranie kluczy publicznych KSeF
		private static readonly TimeSpan REQUEST_TIMEOUT = TimeSpan.FromSeconds(120); //dłuższy niż timeout HttpClient (100s)
		private static readonly TimeSpan STOP_TIMEOUT = TimeSpan.FromSeconds(10);

		private static readonly JsonSerializerOptions _jsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

		private readonly Process _process;
		private readonly StringBuilder _console = new(); //teksty z konsoli programu (przydatne, gdy się nie uruchomi)
		private StreamReader? _output; //potok *.out
		private StreamWriter? _input;  //potok *.in

		public int ProcessId => _process.Id;

		//Teksty z konsoli programu (komplet: po DisposeAsync)
		public string ConsoleText { get { lock (_console) return _console.ToString(); } }

		private ServicesClient(Process process) { _process = process; }

		//Uruchamia program i otwiera potoki
		//Argumenty:
		//	targetUrl:	wartość parametru --TargetUrl
		//	extraArgs:	opcjonalne: dodatkowe parametry programu (zastępują wcześniejsze o tej samej nazwie)
		public static async Task<ServicesClient> StartAsync(string targetUrl, params string[] extraArgs)
		{
			//Foldery na klucze i logi muszą istnieć przed uruchomieniem programu
			Directory.CreateDirectory(TestSettings.CertsFolder);
			Directory.CreateDirectory(TestSettings.LogsFolder);

			var prefix = $"KSeF.Services.Tests.{Guid.NewGuid():N}";
			var start = new ProcessStartInfo(Path.Combine(TestSettings.ServicesFolder, "KSeF.Services.exe"))
			{
				WorkingDirectory = TestSettings.ServicesFolder, //stąd program wczytuje appsettings.json
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
			string[] args = [
				"--PipesPrefix", prefix,
				"--TargetUrl", targetUrl,
				"--CertsFolder", TestSettings.CertsFolder,
				"--LogsFolder", TestSettings.LogsFolder,
				//Wskazujemy plik, który nie istnieje: domyślny (..\KSeF.Services.json) mógłby zmienić powyższe ustawienia
				"--Settings", Path.Combine(TestSettings.DataFolder, "(none).json")
			];
			foreach (var arg in args.Concat(extraArgs)) start.ArgumentList.Add(arg);

			var client = new ServicesClient(new Process() { StartInfo = start });
			try
			{
				await client.ConnectAsync(prefix);
				return client;
			}
			catch
			{
				await client.DisposeAsync();
				throw;
			}
		}

		//Uruchamia proces i otwiera potoki. Kolejność jest istotna: najpierw *.out, potem *.in
		private async Task ConnectAsync(string prefix)
		{
			//Konsolę trzeba stale odczytywać - inaczej program zatrzyma się na zapisie do zapełnionego bufora:
			_process.OutputDataReceived += Collect;
			_process.ErrorDataReceived += Collect;
			_process.Start();
			_process.BeginOutputReadLine();
			_process.BeginErrorReadLine();

			using var cancel = new CancellationTokenSource(START_TIMEOUT);
			var exited = _process.WaitForExitAsync(cancel.Token);

			var pipeOut = new NamedPipeClientStream(".", prefix + ".out", PipeDirection.In, PipeOptions.Asynchronous);
			_output = new StreamReader(pipeOut);
			await Connect(pipeOut);

			var pipeIn = new NamedPipeClientStream(".", prefix + ".in", PipeDirection.Out, PipeOptions.Asynchronous);
			await Connect(pipeIn);
			_input = new StreamWriter(pipeIn) { AutoFlush = true };

			async Task Connect(NamedPipeClientStream pipe)
			{
				var connecting = pipe.ConnectAsync(cancel.Token);
				//Gdy program zakończył się przedwcześnie - nie ma sensu czekać na potok
				if (await Task.WhenAny(connecting, exited) != connecting || !connecting.IsCompletedSuccessfully)
				{
					await cancel.CancelAsync();
					lock (_console) throw new InvalidOperationException($"Cannot connect to KSeF.Services. Its console output:\n{_console}");
				}
			}
		}

		private void Collect(object sender, DataReceivedEventArgs e)
		{
			lock (_console) _console.AppendLine(e.Data);
		}

		//Wysyła żądanie i zwraca jego rezultat
		//Argumenty:
		//	request:	nazwa żądania, np. "GetAuthStatus"
		//	arguments:	opcjonalny: obiekt z argumentami żądania (nazwy pól - jak w Opis.md)
		//Gdy KSeF.Services zwróci błąd - zgłasza ServicesException
		public async Task<JsonElement> SendAsync(string request, object? arguments = null)
		{
			if (_input == null || _output == null) throw new InvalidOperationException("Pipes are not connected");
			using var cancel = new CancellationTokenSource(REQUEST_TIMEOUT);

			if (arguments == null)
				await _input.WriteLineAsync(request.AsMemory(), cancel.Token);
			else
			{	//Tabulacja na końcu linii żądania oznacza, że w następnej są jego argumenty.
				//(Ich JSON nie zawiera znaków końca linii, więc nie trzeba stosować zamienników z EOLReplacements)
				await _input.WriteLineAsync((request + '\t').AsMemory(), cancel.Token);
				await _input.WriteLineAsync(JsonSerializer.Serialize(arguments, _jsonOptions).AsMemory(), cancel.Token);
			}

			var line = await _output.ReadLineAsync(cancel.Token) ?? throw new EndOfStreamException($"No response to '{request}'");
			using var document = JsonDocument.Parse(line.Replace((char)2, '\n').Replace((char)3, '\r')); 
			var result = document.RootElement.Clone();

			if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("exception", out var error))
				throw new ServicesException(request, error.GetProperty("internalType").GetString() ?? "", 
														error.GetProperty("exceptionDescription").GetString() ?? "");
			return result;
		}

		//Kończy działanie programu
		public async ValueTask DisposeAsync()
		{
			try
			{
				if (_input != null) await _input.WriteLineAsync("END");
				using var cancel = new CancellationTokenSource(_input != null ? STOP_TIMEOUT : TimeSpan.Zero);
				await _process.WaitForExitAsync(cancel.Token);
			}
			catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
			{	//Nie udało się zakończyć normalnie (albo program w ogóle się nie uruchomił)
				try { _process.Kill(); } catch (InvalidOperationException) { }
			}
			finally
			{
				try { _input?.Dispose(); } catch (IOException) { } //druga strona potoku jest już zamknięta
				_output?.Dispose();
				_process.Dispose();
			}
		}
	}
}
