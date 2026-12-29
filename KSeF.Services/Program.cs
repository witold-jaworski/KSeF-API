using System.Text;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using KSeF.Services.Api;
using KSeF.Services.Test;
using KSeF.Client.DI;

namespace KSeF.Services
{
	public class Program
    {
		private const string ScreenHeader = "KSeF.Services, version {0}. Copyright (c) 2025-2027 Witold Jaworski.\nThis software is released under the MIT license terms.\n";

		private const string UsageDetails = @"
			Key command-line parameters:

			--PipesPrefix      unique name prefix for the pipes opened by this server (program)

			--TargetUrl        The API server. For KSeF servers use the TEST, DEMO and PROD symbols. 
			                   If omitted, the TEST server is assumed.

			Usage examples:

			Ksef.Services.exe --PipesPrefix ""8281322"" --TargetUrl DEMO

			Ksef.Services.exe --PipesPrefix ""7781455"" --TargetUrl ""https://jsonplaceholder.typicode.com""
			
			This program provides access to KSeF API via named pipes, internally handling all required advanced operations 
			related to encrypting/decrypting/hashing or PKI keys and certificates. This makes KSeF API accessible for most 
			programming languages, including scripts. For more details, see the documentation (..\Readme.md).

			Program terminated.
			";

		//Pomocinicze pole na konfigurację tego serwisu (używane przez Config {get;})
		private static IConfiguration? _configuration;
		private static ServicesState? _state;
		
		private const string UTF8 = "utf-8"; //dla porządku, aby nie popełnić literówki

		//------------------------------------------------------------------------------------------------------------

		//Procedura główna, wywoływana przez Startup.Main()
        internal static void Run(string[] args)
        { 
			Console.WriteLine(String.Format(ScreenHeader.Replace('\t',' '), ProgramVersion())); //Przedstawmy się!

#if DEBUG
			/*								WARUNKOWA DEZAKTYWACJA Debug.Assert()
			Sądziłem, że w .NET, tak jak w innych środowiskach programistycznych, Assert(<false>) wywoła w programie 
			skompilowanym z #DEBUG jakiś wyjątek. Tutaj, gdy śledzisz aplikację w Visual Studio, Assert(<false>) 
			zachowuje się "jak baranek" - ot, zatrzyma  wykonywanie jak breakpoint, i potem możesz je kontynuować. 
			Ku mojemu zaskoczeniu, w aplikacjach "linii poleceń" których nie śledzi się w debugerze, .NET Assert() 
			po prostu kończy działanie programu! Pokazuje wtedy tylko komunikat w konsoli. Ale w pliku logu - już nie. 
			Ta aplikacja normalnie działa ukryta, więc przyczyna takiego wyłączenia nie zostaje w żaden sposób trwale 
			odnotowania - ot, program nagle się wyłączał w trakcie wywołania.

			O ile KSeF.Services "zniesie" bez problemu każdy wyjątek zgłoszony w obsłudze żądania, to jego niekontrolowane 
			(z punktu widzenia Klienta) zakończenie tworzy wiele problemów. Wywołania Debug.Assert() pełnią w tym kodzie 
			rolę pomocniczą. Dodawałem je zazwyczaj aby wyeliminować ostrzeżenia kompilatora o "możliwej warości null". 
			Dlatego poniższe line dezaktywują wszystkie Debug.Assert() w konfiguracji #DEBUG, gdy program nie jest debugowany.
			 */
			if (!Debugger.IsAttached)
			{
				System.Diagnostics.Trace.Listeners.Clear();
				Console.WriteLine("Compiled as: " + Compat.TARGET_NAME + " DEBUG, running with assertions disabled");
			}
			else 
			{
				Console.WriteLine("Compiled as: " + Compat.TARGET_NAME + " DEBUG, running in debugged session");
			}
#else
			Console.WriteLine("Compiled as: " + Compat.TARGET_NAME + " RELEASE");
#endif
			Console.WriteLine($"Reference (root) folder: '{FullPath(".")}'\n");

			var builder = Host.CreateApplicationBuilder(args); //W tym momencie builder.Configuration zawiera argumenty programu i ustawienia wczytane z appsettings.json

			//Wczytujemy plik z konfiguracją (KSeF.Services.json, lub inny - wskazany w parametrze "Settings"). 
			//Trzeba to zrobić tutaj, przed odczytaniem jakiegokolwiek parametru. *NIE WSTAWIAM DOMYŚLNEJ WARTOŚCI "Settings" DO KONFIGURACJI*
			LoadConfigurationFile(builder, builder.Configuration["Settings"]??"../*"); //domyślnie (gdy nie ma "Settings"): szukaj pliku z konfiguracją w folderze nadrzędnym
			//Późniejsze źródło nadpisuje wcześniejsze, więc argumenty programu dodajemy jeszcze raz, po pliku. (Linia poleceń ma pierwszeństwo)
			builder.Configuration.AddCommandLine(args);

			Environment.ExitCode = 1; //Na początku należy pesymistycznie założyć, że koniec nie będzie normalny...
			builder.Logging.AddFileLogger();
			
			string targetUrl = builder.Configuration["TargetUrl"] ?? KsefEnvironmentsUris.TEST; //Url serwera API: gdy nie podano, to TEST KSeF

			//Serwisy udostępnione przez program zależą od argumentu z url serwera:
			switch (targetUrl.ToLower())
			{
				//Serwer ToDo (zupełnie inne polecenia)
				case "https://jsonplaceholder.typicode.com": 
					//Zarejestruj serwisy dla prostego klienta testowego:
					builder.Services.AddTestClient(targetUrl);
					break;

				//serwery API KSeF:
				case "test":
				case "local":
				case "local:test":
					builder.Services.AddApiClient(KsefEnvironmentsUris.TEST, targetUrl);
					break;
				case "demo":
				case "local:demo":
					builder.Services.AddApiClient(KsefEnvironmentsUris.DEMO, targetUrl);
					break; 
				case "prod":
				case "local:prod":
					builder.Services.AddApiClient(KsefEnvironmentsUris.PROD, targetUrl);
					break;
				default:
					//Podano adres wprost - diabli wiedzą, co to jest 
					builder.Services.AddApiClient(targetUrl,"???");
					break;
			}

			//Usuwam domyślne logowanie żądań HTTP, bo jest nieadekwatne dla potrzeb użytkowników tej aplikacji
			//(zaimplementowałem własne - por. klasa HttpRequestObserver, wykorzystywana przez serwis Worker)
			builder.Services.ConfigureHttpClientDefaults(configure => configure.RemoveAllLoggers());
#if NETFRAMEWORK
			Net48.HttpSettings.Apply();
			Net48.HttpCompatHandler.AddToAllClients(builder.Services); //m.in. zgłasza żądania HTTP klasie HttpRequestsObserver
#endif
			
			//Wstawiamy nasze serwisy: 
			builder.Services.AddHostedService<Worker>();
			builder.Services.AddHostedService<Indicator>();

			//Tworzymy hosta (w tym momencie są tworzone instancje loggerów itp.)
			var host = builder.Build(); 

			//Odczytujemy konfigurację (udostępniana serwisom poprzez statyczny Program.Config {get;})
			_configuration = host.Services.GetRequiredService<IConfiguration>();

			//Poniżej uzupełniam brakujące ustawienia w konfiguracji tej aplikacji wartościami domyślnymi,
			//by nie rozważać w daszych częściach programu, czy jakiś parametr istnieje, czy nie.

			//StatusFrequency: największa częstotliwość (Hz), z jaką w opcjonalnym potoku diagnostycznym "*.sta" 
			//będzie raportowany stan serwisów hosta (np. kiedy można już odczytać dane). Odpowiada za to serwis Indicator.
			if (_configuration["StatusFrequency"] == null) _configuration["StatusFrequency"] = "5"; //max. częstotliwość raportowania stanu serwisów w potoku "*.sta"

			//LogsFolder: folder na pliki logów dziennych (może być ścieżka względna, względem folderu z plikiem *.exe tego programu):
			if (_configuration["LogsFolder"] == null) _configuration["LogsFolder"] = "..\\logs"; //domyślnie program jest w \bin, a obok jest \logs

			//CertsFolder: folder na pliki certyfikatów (może być ścieżka względna, względem folderu z plikiem *.exe tego programu):
			if (_configuration["CertsFolder"] == null) _configuration["CertsFolder"] = "..\\certs"; //domyślnie program jest w \bin, a obok jest \logs

			//CertsCheckBefore: Zacznij próbowac pobrać nowy certyfikat z serwera na podaną w tym parametrze liczbę dni przed upływem terminu
			//publicznego certyfikatu serwera obecnie przechowywanego w CertsFolder. (Uwzględnia najstarszy z umieszczonych na tej liście)
			if (_configuration["CertsCheckBefore"] == null) _configuration["CertsCheckBefore"] = "5"; 

			//OutputEncoding: dotyczy potoków .out i .sta (program jakoś poprawnie wykrywa enkodowanie dla danych wejściowych w potoku .in)
			//domyślnie .NET przyjmuje "utf-8", dlatego (wbrew przyjętym tu konwencjom) poniższa linia jest niepotrzebna:
			//if (_configuration["OutputEncoding"] == null) _configuration["OutputEncoding"] = UTF8; //może być "windows-1250"

			//W związku z tym, że w  komunikacji poprzez potoki nie możemy polegać na standardowych metodach EndOfStream lub podobnych,
			//cała wymieniana paczka danych musi technicznie stanowić 1 linię. W związku z tym nadawca (Klient lub Servwer) musi zamienić
			//każdy znak CR i LF w przesyłanym tekście na ustalone znaki zastępcze, a odbiorca musi tę zamianę odwrócić.
			//W razie czego można te kody ustalić w pliku appsettings.json w sekcji "EOLReplacements":{ "CR" : <kod>, "LF": <kod> }.
			//Domyślnie to:
			if (_configuration["EOLReplacements:CR"] == null) _configuration["EOLReplacements:CR"] = "3"; //kod ASCII znaku zastępczego
			if (_configuration["EOLReplacements:LF"] == null) _configuration["EOLReplacements:LF"] = "2"; //kod ASCII znaku zastępczego

			_configuration["TargetUrl"] = targetUrl; //gdy NIE podasz tego parametru w linii poleceń (ani w pliku z konfiguracją) - to będzie KSeF TEST.

			//Ten argument musi być podany:
			if (_configuration["PipesPrefix"] == null)
			{
				Console.WriteLine("Missing required 'PipesPrefix' argument.\n" + UsageDetails.Replace('\t', ' '));
				return; //Zwracamy ExitCode = 1.
			}

			//Nadajemy stan programowi (do raportowania przez Indicator)
			_state = new ServicesState();

			//Uruchamiamy serwisy:
			host.Run();

			Environment.ExitCode = 0; //.. a jednak udało się zakończyć działanie w sposób kontrolowany.
        }

		//--- W klasie Program umieszczam statyczne metody i właściwości, traktując ją jako bibiotekę procedur dla serwisów  ----

		//Konfiguracja programu
		public static IConfiguration Config
		{
			get
			{
				if (_configuration == null) throw new InvalidOperationException("Attempt to access program configuration, which has not been initialized (yet).");
				return _configuration;
			}
		}
		//Pomocnicza (by nie "nadziać" się na exception właściwości Config
		public static bool HasConfiguration { get { return _configuration != null; } }

		//Aktualny serwer (tylko małe litery)
		public static string TargetUrl 
		{ 
			get 
			{
				if (_configuration == null) return String.Empty; 
				string url = _configuration["TargetUrl"] ?? String.Empty; 
				return url.ToLower();
			} 
		}

		//Zwraca true, gdy działamy z TargetUrl=Local
		//(dodana wyłącznie po to, by ie zrobić gdzieś w kodzie literówki w tekście "local")
		public static bool IsRunningLocal { get { return TargetUrl.StartsWith("local"); } }

		//Stan serwisów hosta (tj. tego programu)
		public static ServicesState State
		{
			get
			{
				if (_state == null) throw new InvalidOperationException("Attempt to access program state, which has not been initialized (yet).");
				return _state;
			}
		}

		//Ładuje plik konfiguracyjny KSeF.Services.json lub inny, podany w --Settings
		//(o ile jest co załadować)
		//Argumenty:
		//	path: aktualna wartość parametru Settings. Może się kończyć "\*", jeżeli nazwa pliku to KSeF.Services.json
		private static void LoadConfigurationFile(HostApplicationBuilder builder, string path)
		{
			string dir = Path.GetDirectoryName(path)??"."; //Gdy path == null, szukaj tego pliku w folderze z binariami.
			string fname = Path.GetFileName(path);
			if (fname == null || fname == "*") //Gdy nie podano nazwy pliku - podstaw aktualną nazwę pliku wykonywalnego z rozszerzeniem .json:
				fname = $"{builder.Environment.ApplicationName}.json";
			dir = FullPath(dir);
			if (File.Exists(Path.Combine(dir, fname)))
			{
				Console.WriteLine($"Loaded configuration file: '{dir}\\{fname}'\n");
				builder.Configuration
					.SetBasePath(dir)
					.AddJsonFile(fname);
			}
			else Console.WriteLine($"Configuration file: '{dir}\\{fname}' does not exist\n");
		}

		//Zwraca numer wersji programu
		private static string ProgramVersion()
		{
			System.Reflection.Assembly assembly = System.Reflection.Assembly.GetExecutingAssembly();
			System.Diagnostics.FileVersionInfo info = System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location); //GetVersionInfo(assembly.CodeBase.Replace("file:///", ""))
			return (info.FileVersion ?? "???").ToString();
		}

		//Zwraca zawsze pełną ścieżkę
		//Argumenty:
		//  path: ścieżka, która może być względna
		//Ścieżki względne "urealnia" od folderu programu
		static public string FullPath(string path)
		{
			path = Environment.ExpandEnvironmentVariables(path);    //Aby można było stosować %temp%
			if (System.IO.Path.IsPathRooted(path) == false) path = AppContext.BaseDirectory + path;
			return Path.GetFullPath(path);
		}

		//Zwraca uprawnienia do potoków programu: pełny dostęp mają właściciel, administratorzy i SYSTEM, a inne konta - żadnego.
		//(Domyślne uprawnienia Windows różnią się tym, że każdy może czytać z potoku - a w *.out są m.in. tokeny dostępowe).
		//Właściciel to konto użytkownika, albo grupa administratorów, gdy program działa z jej uprawnieniami. Dlatego Klient bez
		//uprawnień administratora nie może wtedy sterować programem, który je ma. Nie dodawaj tu wprost konta użytkownika, bo to umożliwisz!
		private static PipeSecurity PipeAccess()
		{
			using var identity = WindowsIdentity.GetCurrent();
			var result = new PipeSecurity();
			Allow(identity.Owner ?? throw new InvalidOperationException("Cannot determine the owner of the current process."));
			Allow(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
			Allow(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
			return result;

			void Allow(SecurityIdentifier account) => result.AddAccessRule(new PipeAccessRule(account, PipeAccessRights.FullControl, AccessControlType.Allow));
		}

		//Zwraca zainicjowany potok o nazwie składającej się z argumentu PipesPrefix i podanej końcówki
		//Argumenty:
		//	suffix:			końcówka nazwy potoku (".in", ".out", ".sta", ...).
		//					Końcówka ".in" jest dla potoków z których serwer czyta, a ".out" - do których pisze
		//					Pozostawiam jako parametr wymagany wyłącznie dla większej czytelności kodu (mógłbym ".in" i ".out" uzależnić od <forInput>)
		//  stoppingToken:  Token, przekazywany przez IHost do "wszystkiego co asynchroniczne" (argument IWorker.ExecuteTask. przekazuję dalej)
		//	forInput:	opcjonalny. Jeżeli false (domyślny), to potok wyjściowy (z punktu widzenia serwera: PipeDirecton.Out)
		//  logger:		opcjonalny: Jeżeli podany: odnotuje operację na poziomie Debug
		// Zwracany obiekt to albo StreamReader albo StreamWriter
		public static async Task<Object> CreateNamedPipeAsync(string suffix, CancellationToken stoppingToken, bool forInput = false, ILogger? logger = null)
		{
			Object result; //Na wszelki wypadek
			string name = Config["PipesPrefix"] + suffix;
			var pipe = NamedPipeServerStreamAcl.Create(name, forInput ? PipeDirection.In : PipeDirection.Out, 
														1, PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, PipeAccess()); //1: tylko jeden Klient
			
			logger?.LogDebug("Waiting for connection on {dir} pipe named '{Pipe}'...", forInput ? "input" : "output", name);

				await Compat.WaitForConnectionAsync(pipe, stoppingToken); //Czeka na skrypt: albo Set p = fso.CreateTextFile("\\.\pipe\{pipeName}.in",True,True) gdy forInput = true
																	// albo Set c = fso.OpenTextFile("\\.\pipe\{pipeName}.out",ForReading) gdy forInput = false

			logger?.LogInformation("Client connected to {dir} pipe named '{Pipe}'", forInput ? "input" : "output", name);

			if (forInput) //potok wejściowy (do serwera)
			{
				result = new StreamReader(pipe);
			}
			else //potok wychodzący (z serwera)
			{
				Encoding? encoding = CodePagesEncodingProvider.Instance.GetEncoding(Config["OutputEncoding"]??UTF8); //dla "utf-8" (UTF8) ta linia zwraca null

				var stream = (encoding == null? 
								 new StreamWriter(pipe) :			 //"utf-8" oznacza enkodowanie domyślne (Nie wiem dlaczego, ale gdy tutaj wpisałem Encoding.UTF8, to stream nie działał)
							     new StreamWriter(pipe, encoding)
							  );
				stream.AutoFlush = true; //Włącz AutoFlush, bo inaczej, gdy zaczniesz pisać do Klienta, ten będzie czekał, aż jawnie wywołasz .Flush()!
				result = stream;
			}
			return result;
		}

		//Zamyka obiekt utworzony przez CreatedNamedPipe
		//Argumenty:
		//	pipeIn:	zamykany obiekt 
		//			Przekazywany poprzez referencję - procedura zmienia jego wartość na null.
		//  logger:	opcjonalny: Jeżeli podany: odnotuje operację na poziomie Debug
		public static void DisposeNamedPipeReader(ref StreamReader reader, ILogger? logger)
		{
			if (reader != StreamReader.Null)
			{
				logger?.LogInformation("Closing input pipe '{name}'", reader.BaseStream.ToString());
				try //nie miałem problemów z zamykaniem potoku wejściowego, ale tak - na wszelki wypadek:
				{
					reader.Close();
					reader.Dispose();
				}
				catch (Exception ex)
				{
					logger?.LogError(ex, "Unexpected error while closing this input stream:");
				}
				finally
				{
					reader = StreamReader.Null;
				}
			}
		}
		//Zamyka obiekt utworzony przez CreatedNamedPipe
		//Argumenty:
		//	writer:	zamykany obiekt 
		//			Przekazywany poprzez referencję - procedura zmienia jego wartość na null.
		//  logger:	opcjonalny: Jeżeli podany: odnotuje operację na poziomie Debug
		public static void DisposeNamedPipeWriter(ref StreamWriter writer, ILogger? logger)
		{
			if (writer != StreamWriter.Null) 
			{ 
				logger?.LogInformation("Closing output pipe '{name}'", writer.BaseStream.ToString());
				try //Jeżeli nie odczytałeś ostatniej linii wystawionej przez któryś z potoków wychodzączych,
					//to te protestują w tym miejscu przeciwko zamknięciu:
				{   //Rozwiązanie: tuż przed wywołaniem zamknięcia potoku Out, Klient powinien wczytać wszystko, co mu serwer w nim wystawił.
					writer.Close();
					writer.Dispose();
				}
				catch (Exception ex)
				{
					logger?.LogError(ex, "Unexpected error while closing this output stream:");
				}
				finally
				{  writer = StreamWriter.Null; }
			}
		}
	}
}