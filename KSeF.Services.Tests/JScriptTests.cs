using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace KSeF.Services.Tests
{
	//Uruchamia przykładowe skrypty z folderu KSeF.Services\client\JScript.
	//Skrypty same uruchamiają KSeF.Services.exe, więc ta klasa nie korzysta z KsefSession.
	//(Należy do tej samej kolekcji tylko po to, by nie działała równolegle z innymi testami online)
	[Collection(KsefCollection.NAME)]
	public class JScriptTests
	{
		private static readonly TimeSpan SCRIPT_TIMEOUT = TimeSpan.FromMinutes(3);
		private static readonly string _dataFolder = Path.Combine(TestSettings.DataFolder, "jscript");
		private static readonly string _tokenFile = Path.Combine(_dataFolder, "refreshToken.txt"); //zapisuje go auth-certificate.wsf
		//cscript.exe pisze w stronie kodowej konsoli (np. 852). Jego opcja //U (Unicode) nie działa, gdy wyjście jest przekierowane
		private static readonly Encoding _consoleEncoding = 
			CodePagesEncodingProvider.Instance.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage) ?? Encoding.UTF8;

		//Uwierzytelnienie certyfikatem, a potem uzyskanie nowego tokena dostępowego za pomocą zapisanego refresh tokena
		[Fact]
		public async Task Authenticate()
		{
			Directory.CreateDirectory(_dataFolder);
			var sealFile = Path.Combine(_dataFolder, "seal.pem");
			File.Delete(_tokenFile); //aby mieć pewność, że zapisał go ten przebieg
			File.Delete(sealFile);  //skrypt nie sprawdza ważności certyfikatu, więc za każdym razem tworzy go od nowa

			await RunAsync("auth-certificate.wsf", "/nip:" + TestSettings.NIP);
			Assert.True(File.Exists(_tokenFile));
			//Czy polskie znaki dotarły do programu bez zniekształceń?
			using (var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(sealFile)))
				Assert.Contains("Przykładowa Spółka", certificate.Subject);

			await RunAsync("auth-refresh-token.wsf");
		}

		//Lista faktur, z użyciem zapisanego refresh tokena
		[Fact]
		public async Task ListInvoices()
		{
			await EnsureTokenAsync();
			var output = await RunAsync("list-invoices.wsf", "/days:2", "/max:120"); //120: wymusza pobranie drugiej strony (o ile jest tyle faktur)
			Assert.Contains("Liczba faktur:", output);
		}

		//Wysłanie dwóch nowych faktur, a potem powtórnie jednej z nich (KSeF ma ją odrzucić jako duplikat)
		[Fact]
		public async Task SendInvoices()
		{
			await EnsureTokenAsync();
			var folder = Path.Combine(_dataFolder, "sent");
			if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);

			var output = await RunAsync("send-invoices.wsf", "/count:2");
			var numbers = Regex.Matches(output, $@"Numer KSeF: ({TestSettings.NIP}-\S+)").Select(m => m.Groups[1].Value).ToArray();
			Assert.Equal(2, numbers.Length);
			Assert.Equal(2, Regex.Count(output, $"Link do kodu QR: https://.+/invoice/{TestSettings.NIP}/"));
			var upo = File.ReadAllText(Assert.Single(Directory.GetFiles(folder, "UPO-*.xml")));
			Assert.All(numbers, number => Assert.Contains(number, upo));

			var file = Directory.GetFiles(folder, "JS-*-1.xml").Single();
			output = await RunAsync("send-invoices.wsf", expectedCode: 1, "/file:" + file);
			Assert.Contains("ODRZUCONA: 440", output);
			Assert.Contains("Numer KSeF oryginału: " + numbers[0], output);
		}

		//Dwa kolejne pobrania: drugie ma zacząć od chwili, na której skończyło się pierwsze
		[Fact]
		public async Task DownloadInvoices()
		{
			await EnsureTokenAsync();
			var folder = Path.Combine(_dataFolder, "received");
			if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
			File.Delete(Path.Combine(_dataFolder, "receivedTo-Subject2.txt"));

			var output = await RunAsync("download-invoices.wsf", "/subject:Subject2", "/days:0.1");
			var count = int.Parse(Regex.Match(output, @"Liczba pobranych faktur: (\d+)").Groups[1].Value);
			Assert.Equal(count, Directory.GetFiles(Path.Combine(folder, "Subject2"), "*.xml").Length);
			var next = Regex.Match(output, @"Następnym razem zacznę od: (\S+)").Groups[1].Value;
			Assert.NotEmpty(next);

			output = await RunAsync("download-invoices.wsf", "/subject:Subject2");
			Assert.Contains("Faktury zapisane w KSeF od: " + next, output);
		}

		//Refresh token jest ważny 7 dni. Uwierzytelnij się tylko wtedy, gdy go nie ma, albo zaraz wygaśnie
		private static async Task EnsureTokenAsync()
		{
			if (!File.Exists(_tokenFile) || File.GetLastWriteTime(_tokenFile) < DateTime.Now.AddDays(-6))
				await RunAsync("auth-certificate.wsf", "/nip:" + TestSettings.NIP);
		}

		//Wykonuje skrypt i sprawdza, czy zakończył się sukcesem (kodem 0). Zwraca teksty, które wyświetlił
		private static Task<string> RunAsync(string script, params string[] args) => RunAsync(script, expectedCode: 0, args);

		//Wykonuje skrypt i sprawdza, czy zakończył się podanym kodem. Zwraca teksty, które wyświetlił
		private static async Task<string> RunAsync(string script, int expectedCode, params string[] args)
		{
			var start = new ProcessStartInfo("cscript.exe")
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = _consoleEncoding,
				StandardErrorEncoding = _consoleEncoding
			};
			string[] all = ["//Nologo", Path.Combine(TestSettings.ScriptsFolder, script),
							"/services:" + TestSettings.ServicesFolder, "/data:" + _dataFolder, .. args];
			foreach (var arg in all) start.ArgumentList.Add(arg);

			using var process = Process.Start(start)!;
			var output = process.StandardOutput.ReadToEndAsync();
			var errors = process.StandardError.ReadToEndAsync();
			using var cancel = new CancellationTokenSource(SCRIPT_TIMEOUT);
			try
			{
				await process.WaitForExitAsync(cancel.Token);
			}
			catch (OperationCanceledException)
			{
				process.Kill(entireProcessTree: true); //razem z KSeF.Services.exe, uruchomionym przez skrypt
				throw new TimeoutException($"Script {script} not completed in {SCRIPT_TIMEOUT}");
			}
			Assert.True(process.ExitCode == expectedCode, $"{script} ended with code {process.ExitCode}:\n{await output}{await errors}");
			return await output;
		}
	}
}
