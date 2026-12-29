using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace KSeF.Services.Tests
{
	//Program otwiera przy starcie biblioteki z listy Preload\<wariant>.txt (por. Startup.cs). Gdy lista jest nieaktualna,
	//działa nadal, ale wolniej startuje z udziału sieciowego. Ten test wykrywa biblioteki, których na niej brakuje.
	//(Kompilacja net9.0 używa środowiska .NET z komputera, więc jego bibliotek nie sprawdza. Pełną kontrolę daje opublikowana wersja programu).
	public class PreloadTests
	{
		//W trybie TEST program rejestruje także żądania KSeF. (Nie łączy się z nim, gdy w data\certs są ważne klucze publiczne)
		[Theory]
		[InlineData("Local:TEST")]
		[InlineData(TestSettings.TARGET)]
		public async Task ListIsComplete(string targetUrl)
		{
			var folder = TestSettings.ServicesFolder;
			var variant = File.Exists(Path.Combine(folder, "KSeF.Services.dll")) ? "net9.0" : "net48";
			var list = File.ReadAllLines(Path.Combine(TestSettings.PreloadFolder, variant + ".txt"));

			await using var client = await ServicesClient.StartAsync(targetUrl);
			var loaded = GetMappedFiles(client.ProcessId)
				.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				.Select(f => Path.GetFileName(f)!)
				.Where(name => name != "KSeF.Services.dll" && File.Exists(Path.Combine(folder, name)))
				.Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();

			Assert.Contains("KSeF.Client.dll", loaded); //czy odczyt się powiódł?
			Assert.Equal([], loaded.Except(list, StringComparer.OrdinalIgnoreCase));
		}

		//Parametr --Preload jest odczytywany w Startup.cs, bez udziału konfiguracji programu
		[Theory]
		[InlineData(true)]
		[InlineData(true, "--Preload", "true")]
		[InlineData(false, "--Preload", "false")]
		[InlineData(false, "/preload", "FALSE")]
		[InlineData(false, "--Preload=false")]
		[InlineData(false, "Preload=false")]
		public async Task CanBeSwitchedOff(bool active, params string[] args)
		{
			var client = await ServicesClient.StartAsync("Local:TEST", args);
			await using (client) await client.SendAsync("#ToBase64", new { text = "test" });

			Assert.Contains("Target server", client.ConsoleText); //czy w konsoli są wpisy dziennika?
			Assert.Equal(active, !client.ConsoleText.Contains("preloading of program libraries is switched off"));
		}

		//------------------ Pliki wczytane do pamięci procesu ----------------------
		//(Process.Modules nie zawiera bibliotek wczytanych przez .NET Framework)

		private static List<string> GetMappedFiles(int processId)
		{
			const uint MEM_COMMIT = 0x1000, MEM_MAPPED = 0x40000, MEM_IMAGE = 0x1000000;
			using var process = Process.GetProcessById(processId);
			var result = new List<string>();
			var name = new StringBuilder(1024);
			nint address = 0;
			while (VirtualQueryEx(process.Handle, address, out var info, Marshal.SizeOf<MemoryInfo>()) != 0)
			{
				if (info.State == MEM_COMMIT && info.Type is MEM_MAPPED or MEM_IMAGE
					&& GetMappedFileNameW(process.Handle, info.BaseAddress, name, name.Capacity) > 0) result.Add(name.ToString());
				address = info.BaseAddress + info.RegionSize;
			}
			return result;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct MemoryInfo
		{
			public nint BaseAddress, AllocationBase;
			public uint AllocationProtect, Reserved1;
			public nint RegionSize;
			public uint State, Protect, Type, Reserved2;
		}

		[DllImport("kernel32.dll")]
		private static extern nint VirtualQueryEx(nint process, nint address, out MemoryInfo info, nint size);
		[DllImport("psapi.dll", CharSet = CharSet.Unicode)]
		private static extern int GetMappedFileNameW(nint process, nint address, StringBuilder name, int size);
	}
}
