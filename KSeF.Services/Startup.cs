using System.IO;
using System.Threading;

namespace KSeF.Services
{
	//Początek programu. Przyspiesza pierwsze uruchomienie z udziału sieciowego.
	//.NET wczytuje biblioteki *.dll jedna po drugiej, a program antywirusowy sprawdza każdą z nich przy pierwszym otwarciu
	//(Windows Defender: ok. 0,1 s na plik z udziału, razem kilka sekund). Dlatego otwieramy je wcześniej, w kilku wątkach naraz:
	//są wtedy sprawdzane równolegle, a .NET dostaje pliki już sprawdzone.
	internal static class Startup
	{
		private const string LIST = "Preload.txt"; //zasób: nazwy bibliotek wczytywanych przy starcie (plik Preload\<wariant>.txt)
		private const int THREADS = 8;
		private const string SWITCH = "Preload"; //parametr linii poleceń: "--Preload false" wyłącza to przyspieszenie

		private static readonly List<string> _files = [];
		private static int _last = -1; //indeks ostatnio otwieranego pliku

		//Zwraca false, gdy przyspieszenie zostało wyłączone (albo nie udało się odczytać listy bibliotek)
		public static bool IsPreloading { get { return _files.Count > 0; } }

		//UWAGA: ta metoda nie może używać żadnych klas z bibliotek programu, bo .NET wczytałby je, zanim zacznie się wykonywać.
		public static void Main(string[] args)
		{
			if (IsEnabled(args)) OpenLibraries();
			Program.Run(args);
		}

		//Odczytuje parametr SWITCH wprost z argumentów programu, bo konfiguracja (Program.Config) wymaga bibliotek, które mamy dopiero otworzyć.
		//Rozpoznaje te same formy zapisu: "--Preload false", "/Preload false", "--Preload=false", "Preload=false". Wyłącza każda wartość inna niż "true"
		private static bool IsEnabled(string[] args)
		{
			bool result = true;
			for (int i = 0; i < args.Length; i++)
			{
				string name = args[i].TrimStart('-', '/');
				string? value = null;
				if (name.StartsWith(SWITCH + "=", StringComparison.OrdinalIgnoreCase)) value = name.Substring(SWITCH.Length + 1);
				else if (name.Length < args[i].Length && i + 1 < args.Length && name.Equals(SWITCH, StringComparison.OrdinalIgnoreCase)) value = args[++i];
				if (value != null) result = value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
			}
			return result;
		}

		//Otwiera i zamyka w tle biblioteki z listy. Nie czeka na zakończenie i nie zgłasza błędów: to tylko przyspieszenie startu
		private static void OpenLibraries()
		{
			try
			{
				using (var reader = new StreamReader(typeof(Startup).Assembly.GetManifestResourceStream(LIST)!))
					while (reader.ReadLine() is string name) if (name.Length > 0) _files.Add(Path.Combine(AppContext.BaseDirectory, name));

				for (int i = 0; i < THREADS; i++) new Thread(OpenNext) { IsBackground = true }.Start();
			}
			catch (Exception) { }
		}

		private static void OpenNext()
		{
			for (int i = Interlocked.Increment(ref _last); i < _files.Count; i = Interlocked.Increment(ref _last))
			{
				try
				{
					//W kompilacji net9.0 bez dołączonego środowiska .NET części tych plików nie ma
					if (File.Exists(_files[i])) new FileStream(_files[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete).Dispose();
				}
				catch (Exception) { }
			}
		}
	}
}
