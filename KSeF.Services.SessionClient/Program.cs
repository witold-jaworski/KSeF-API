using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using KSeF.Services.Tests;

namespace KSeF.Services.SessionClient
{
	//Klient KSeF.Services, uruchamiany przez Test-Sessions.ps1 w różnych sesjach i na różnych kontach Windows.
	//Argumenty:
	//	--mode		check:	uruchamia KSeF.Services i wykonuje listę poleceń lokalnych (por. Checks.cs)
	//				server:	tylko uruchamia KSeF.Services z podanym prefiksem potoków i czeka na jego zakończenie
	//				probe:	sprawdza, czy to konto może otworzyć potoki już działającego KSeF.Services
	//	--services	folder z programem KSeF.Services.exe
	//	--data		folder na dane robocze
	//	--out		plik wynikowy (por. Report.cs)
	//	--prefix	prefiks nazw potoków (server, probe)
	//	--shared	opcjonalny (check): plik z danymi zaszyfrowanymi przez DAPI, wspólny dla wariantów z tym samym kontem
	internal static class Program
	{
		private const string LOCAL = "local:test"; //tryb lokalny: żadnych połączeń z KSeF

		private static async Task<int> Main(string[] args)
		{
			var options = args.Chunk(2).ToDictionary(x => x[0].TrimStart('-'), x => x[1]);
			TestSettings.ServicesFolder = options["services"];
			TestSettings.DataFolder = options["data"];
			var report = new Report(options["out"]);
			try
			{
				report.Info("Środowisko", DescribeSession());
				switch (options["mode"])
				{
					case "check": await CheckAsync(report, options.GetValueOrDefault("shared")); break;
					case "server": await ServeAsync(report, options["prefix"]); break;
					case "probe": await ProbeAsync(report, options["prefix"]); break;
					default: throw new ArgumentException($"nieznany tryb '{options["mode"]}'");
				}
			}
			catch (Exception ex) { report.Error("Klient", ex.Message); }
			report.Complete();
			return 0;
		}

		//Konto, numer sesji i poziom uprawnień, z którymi rzeczywiście działa ten program
		private static string DescribeSession()
		{
			using var identity = WindowsIdentity.GetCurrent();
			using var process = Process.GetCurrentProcess();
			var rights = identity.IsSystem ? "uprawnienia systemowe"
				: new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) ? "administrator" : "zwykłe uprawnienia";
			return $"{identity.Name}, sesja {process.SessionId}, {rights}";
		}

		private static async Task CheckAsync(Report report, string? sharedFile)
		{
			const string CONNECTION = "Połączenie przez potoki";
			ServicesClient ksef;
			try { ksef = await ServicesClient.StartAsync(LOCAL); }
			catch (Exception ex) { report.Error(CONNECTION, ex.Message); return; }

			await using (ksef)
			{
				report.Ok(CONNECTION);
				foreach (var (name, run) in new Checks(ksef, sharedFile).All)
				{
					try { report.Ok(name, await run()); }
					catch (Exception ex) { report.Error(name, ex.Message); }
				}
			}
		}

		private static async Task ServeAsync(Report report, string prefix)
		{
			Directory.CreateDirectory(TestSettings.LogsFolder);
			string[] args = ["--PipesPrefix", prefix, "--TargetUrl", LOCAL,
							"--CertsFolder", TestSettings.CertsFolder, "--LogsFolder", TestSettings.LogsFolder];
			var start = new ProcessStartInfo(Path.Combine(TestSettings.ServicesFolder, "KSeF.Services.exe"), args)
			{
				WorkingDirectory = TestSettings.ServicesFolder,
				UseShellExecute = false,
				CreateNoWindow = true
			};
			using var process = Process.Start(start)!;
			await process.WaitForExitAsync();
			report.Info("KSeF.Services zakończył działanie", $"kod {process.ExitCode}");
		}

		private static async Task ProbeAsync(Report report, string prefix)
		{
			using var output = await TryOpenAsync(report, ".out (odczyt odpowiedzi)", prefix + ".out", PipeDirection.In, 30);
			if (output == null) return;
			using var input = await TryOpenAsync(report, ".in (wysyłanie żądań)", prefix + ".in", PipeDirection.Out, 5);
			if (input == null) return;
			await input.WriteAsync("END\r\n"u8.ToArray());
		}

		//Próbuje otworzyć potok przez podaną liczbę sekund. Zwraca null, gdy się nie udało
		private static async Task<NamedPipeClientStream?> TryOpenAsync(Report report, string name, string pipeName, PipeDirection direction, int seconds)
		{
			var pipe = new NamedPipeClientStream(".", pipeName, direction, PipeOptions.Asynchronous);
			try
			{
				await pipe.ConnectAsync(seconds * 1000);
				report.Info(name, "DOSTĘP");
				return pipe;
			}
			catch (UnauthorizedAccessException) { report.Info(name, "ODMOWA"); }
			catch (TimeoutException) { report.Error(name, "nie znaleziono potoku"); }
			await pipe.DisposeAsync();
			return null;
		}
	}
}
