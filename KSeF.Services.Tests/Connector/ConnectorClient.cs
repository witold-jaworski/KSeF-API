using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace KSeF.Services.Tests.Connector
{
	//Błąd zwrócony przez KSeF.Services. Zawiera pola, z których korzysta Connector (por. KsefServices.CheckErrors w VBA)
	public class ConnectorException(string request, JsonNode exception)
		: Exception($"Request '{request}' failed with {exception["internalType"]} ({exception["hResult"]}): {exception["exceptionDescription"]}")
	{
		public string InternalType { get; } = exception["internalType"]!.GetValue<string>();
		public string ErrorCode { get; } = exception["hResult"]!.GetValue<string>(); //8 cyfr szesnastkowych (staje się Err.Number)
		public string ErrorSource { get; } = exception["exceptionSource"]!.GetValue<string>();
		public string Description { get; } = exception["exceptionDescription"]!.GetValue<string>();
		public double? RetryAfterSeconds { get; } = exception["retryAfterSeconds"]?.GetValue<double>(); //tylko błąd 429
	}

	//Klient, który uruchamia KSeF.Services i rozmawia z nim tak samo, jak klasy KsefServices i PipeClient programu Connector:
	// * te same parametry programu, łącznie z nietypowymi ścieżkami ("..\*", "\."), i katalog bieżący (Dokumenty użytkownika),
	// * potoki otwierane jak zwykłe pliki, synchronicznie. Nie korzysta z potoku *.sta,
	// * do programu wysyła tekst w UTF-16 (poprzedzony BOM), a odpowiedzi czyta w windows-1250,
	// * żądanie i jego argumenty wysyła jednym zapisem.
	public sealed class ConnectorClient : IDisposable
	{
		private const char CR = (char)3, LF = (char)2; //zamienniki znaków nowej linii
		private const int ERROR_PIPE_BUSY = unchecked((int)0x800700E7);
		private static readonly TimeSpan PIPE_TIMEOUT = TimeSpan.FromSeconds(20); //KsefServices:Timeout:NamedPipe w Connector.xml
		private static readonly TimeSpan PIPE_RETRY = TimeSpan.FromMilliseconds(50);
		private static readonly TimeSpan REQUEST_TIMEOUT = TimeSpan.FromMinutes(5); //Connector czeka bez ograniczeń
		private static readonly TimeSpan STOP_TIMEOUT = TimeSpan.FromSeconds(10);

		private readonly Process _process;
		private readonly StringBuilder _console = new();
		private FileStream? _input;    //potok *.in
		private StreamReader? _output; //potok *.out

		private ConnectorClient(Process process) { _process = process; }

		//Uruchamia program i otwiera potoki
		//Argumenty:
		//	offline:		True, gdy program ma działać w trybie lokalnym ("Local:TEST")
		//	environment:	opcjonalne: dodatkowe zmienne środowiskowe programu
		public static ConnectorClient Start(bool offline = false, params (string Name, string Value)[] environment)
		{
			Directory.CreateDirectory(ConnectorSettings.CertsFolder);
			Directory.CreateDirectory(ConnectorSettings.LogsFolder);

			var prefix = Guid.NewGuid().ToString("N"); //Connector używa tu liczby setnych części sekundy od północy
			var start = new ProcessStartInfo(Path.Combine(TestSettings.ServicesFolder, "KSeF.Services.exe"))
			{
				//UWAGA: zapis poniższych parametrów ma być dokładnie taki jak w Connector.xml (KsefServices:Args)
				Arguments = $"--PipesPrefix {prefix} --TargetUrl \"{(offline ? "Local:" : "")}{TestSettings.TARGET}\" --Settings \"..\\*\""
						  + $" --CertsFolder \"{ConnectorSettings.CertsFolder}\\.\" --LogsFolder \"{ConnectorSettings.LogsFolder}\""
						  + " --OutputEncoding \"windows-1250\"",
				WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true, //tylko po to, by w razie błędu pokazać teksty z konsoli programu
				RedirectStandardError = true
			};
			foreach (var (name, value) in environment) start.Environment[name] = value;

			var client = new ConnectorClient(new Process() { StartInfo = start });
			try
			{
				client.Connect(prefix);
				return client;
			}
			catch
			{
				client.Dispose();
				throw;
			}
		}

		private void Connect(string prefix)
		{
			_process.OutputDataReceived += Collect;
			_process.ErrorDataReceived += Collect;
			_process.Start();
			_process.BeginOutputReadLine();
			_process.BeginErrorReadLine();

			//Kolejność i limity czasu - jak w KsefServices.Load:
			_output = new StreamReader(OpenPipe(prefix + ".out", FileMode.Open, FileAccess.Read, 2 * PIPE_TIMEOUT), ConnectorSettings.Ansi);
			_input = OpenPipe(prefix + ".in", FileMode.Create, FileAccess.Write, PIPE_TIMEOUT);
			_input.Write(Encoding.Unicode.GetPreamble()); //CreateTextFile(..., Unicode:=True) zapisuje BOM od razu po otwarciu

			void Collect(object sender, DataReceivedEventArgs e) { lock (_console) _console.AppendLine(e.Data); }
		}

		//Ponawia próby otwarcia potoku, dopóki program go nie utworzy
		private FileStream OpenPipe(string name, FileMode mode, FileAccess access, TimeSpan timeout)
		{
			var watch = Stopwatch.StartNew();
			while (true)
			{
				try
				{	//bufferSize: 0 - aby każdy Write() był od razu jednym zapisem do potoku
					return new FileStream(@"\\.\pipe\" + name, mode, access, FileShare.ReadWrite, bufferSize: 0);
				}
				catch (IOException ex) when (ex is FileNotFoundException || ex.HResult == ERROR_PIPE_BUSY)
				{
					if (watch.Elapsed > timeout || _process.HasExited)
						lock (_console) throw new InvalidOperationException($"Cannot open pipe '{name}'. Console output:\n{_console}", ex);
					Thread.Sleep(PIPE_RETRY);
				}
			}
		}

		//Wysyła żądanie i zwraca jego rezultat (por. KsefServices.Send)
		//Argumenty:
		//	request:	nazwa żądania
		//	arguments:	opcjonalny: argumenty żądania
		//Gdy KSeF.Services zwróci błąd - zgłasza ConnectorException
		public JsonNode Send(string request, JsonObject? arguments = null)
		{
			if (arguments == null) WriteLine(request);
			else WriteLine(request + "\t\r\n" + ConnectorJson.Serialize(arguments).Replace('\n', LF).Replace('\r', CR));

			var reading = Task.Run(_output!.ReadLine);
			if (!reading.Wait(REQUEST_TIMEOUT)) throw new TimeoutException($"No response to '{request}' in {REQUEST_TIMEOUT}");
			var line = reading.Result ?? throw new EndOfStreamException($"No response to '{request}'");

			var result = JsonNode.Parse(line.Replace(LF, '\n').Replace(CR, '\r'))!;
			ResponseShapes.Add(request, result);
			if (result is JsonObject obj && obj["exception"] is JsonObject error) throw new ConnectorException(request, error);
			return result;
		}

		private void WriteLine(string text) => _input!.Write(Encoding.Unicode.GetBytes(text + "\r\n"));

		//Kończy pracę programu (por. KsefServices.Dispose). Zwraca True, gdy program zamknął się sam, bez błędu
		public bool Stop()
		{
			WriteLine("END");
			Thread.Sleep(500); //tyle czeka Connector, zanim zamknie potoki
			ClosePipes();
			return _process.WaitForExit(STOP_TIMEOUT) && _process.ExitCode == 0;
		}

		private void ClosePipes()
		{
			_output?.Dispose();
			_input?.Dispose();
			_output = null;
			_input = null;
		}

		public void Dispose()
		{
			try
			{
				if (_input != null) Stop();
			}
			catch (IOException) { } //program już nie działa
			finally
			{
				ClosePipes();
				try { if (!_process.HasExited) _process.Kill(); } catch (InvalidOperationException) { } //w ogóle się nie uruchomił
				_process.Dispose();
			}
		}
	}
}
