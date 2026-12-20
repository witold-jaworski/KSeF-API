using KSeF.Client.Core.Interfaces.Services;
using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;


namespace KSeF.Services
{
	//Podstawowy serwis: wykonuje polecenia wysłane do strumienia *.in, i po ich zakończeniu zwraca rezultat w strumieniu *.out
    public class Worker(ILogger<Worker> logger, IHostApplicationLifetime hostLifetime, IServiceProvider serviceProvider,
										IServiceScopeFactory scopeFactory, ILogger<HttpRequestsObserver> httpLogger) : BackgroundService
    {
		private const string NODATA = "{}"; //Taki tekst odsyłaj Klientowi, gdy żądanie nie zwróciło żadnej wartości

        private readonly ILogger<Worker> _logger = logger;
		private readonly IHostApplicationLifetime _hostLifetime = hostLifetime;
		private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
		private readonly ILogger<HttpRequestsObserver> _httpLogger = httpLogger; //dla "przelotnych" obiektów, śledzących żądania HTTP (aby nie tworzyć go co chwila)
		private readonly IServiceProvider _serviceProvider = serviceProvider;
		protected override async Task ExecuteAsync(CancellationToken stopToken)
        {
			_logger?.LogInformation("Target server: '{server}', current user: '{user}'", Program.Config["TargetUrl"], Environment.UserName); //Informacyjnie

			StreamWriter pipeOut = (StreamWriter) await Program.CreateNamedPipeAsync(".out", stopToken, logger : _logger);
			//pierwsze await przekazało sterowanie do inicjalizacji następnego serwisu (Indicator)
			StreamReader pipeIn = (StreamReader) await Program.CreateNamedPipeAsync(".in", stopToken, forInput: true, logger: _logger);
			bool canContinue = true;

			//Tu jesteś tylko raz - przy rozpoczęciu pracy
			_logger?.LogDebug("Service started"); //Tu jesteś tylko raz - przy rozpoczęciu pracy

			while (!stopToken.IsCancellationRequested && canContinue) //z tej pętli nie wychodzisz przez cały czas działania serwisu
            { 
				Program.State.Set(ServicesState.STBY, _logger);

				var request = await pipeIn.ReadLineAsync(stopToken);
				var dataToRead = (request != null && request.EndsWith('\t')); //Tabulacja na końcu żądania może być stosowana przez Klienta działającego synchronicznie,
																			  //i oznacza, że do wczytania są jeszcze dane
				request = request?.Trim(); //OK< można usunąć tę ewentualną spację
				_logger?.LogInformation("Received new request: '{request}'\n", request);

				Program.State.Set(ServicesState.NREQ, _logger, request??""); //Kod asynchroniczny lepiej debugować, pozostawiając ten status jest PRZED ew. breakpointem

				using var observer = new HttpRequestsObserver(_httpLogger);
				using (DiagnosticListener.AllListeners.Subscribe(observer))
				if (request != null && request.ToUpper() != "END")
				{
					using IServiceScope scope = _scopeFactory.CreateScope();

						try
						{
							IRequestHandler processor = scope.ServiceProvider.GetRequiredService<IRequestHandlerProvider>()
																						.GetHandlerFor(request, scope.ServiceProvider);
							if (processor.RequiresInput || dataToRead)
							{
								Program.State.Set(ServicesState.WRTE, _logger, request, processor); //Bardzo ważne, aby zmiana stanu była PRZED linią odczytu:
								string? data = await pipeIn.ReadLineAsync(stopToken); dataToRead = false;
								data = data.AsMultiLine(); //"rozpakuj" w ewntualny tekst wieloliniowy
								//_logger?.LogDebug("Received data accompanying request '{request}':\n\n\t{data}\n", request, data?.Replace("\n","\n\t"));
								_logger?.LogRequestData(request, data);
								if (processor.RequiresInput) //Na wszelki wypadek, gdybś po stronie Klienta wysłał coś "przez pomyłkę"
								{
									Program.State.Set(ServicesState.PRCS, _logger, request, processor);
									await processor.PrepareInputAsync(data ?? String.Empty, stopToken);
								}
								else
									_logger?.LogDebug("(?!) Request handler declines processing this data (is it a programmer mistake?)");
							}

							Program.State.Set(ServicesState.WAIT, _logger, request, processor);
							await processor.ProcessAsync(stopToken);
							
							string? result = NODATA;
							if (processor.HasResults)
							{
								result = processor.SerializeResults();
								//_logger?.LogDebug("Sending (processed) result to the caller:\n\n\t{result}\n", result?.Replace("\n", "\n\t"));
								_logger?.LogReturnedData(request, result);
							}
							//Jakieś dane musimy zwrócić ZAWSZE, aby Klient mógł działać w trybie synchronicznym:
							Program.State.Set(ServicesState.READ, _logger, request); //Bardzo ważne, aby zmiana stanu była PRZED linią zapisu:
							
							await pipeOut.WriteLineAsync(result.AsSingleLine()); //Dałem sobie tu spokój ze stopToken, bo nie ma z nim wariantu z argumentem string

							_logger?.LogInformation("Request '{request}' completed.\n", request);
						}
						catch (Exception ex)
						{
							_logger?.LogError(ex, "Error while processing '{request}' request", request); //Odnotuj błąd...
																										  
							if (dataToRead) //Czy przypadkiem Klient nie "wisi" jeszcze na czymś, co wysłał do wczytania? 
							{ //Jezeli tak, to wczytaj tę linię (zapewne z danymi) - aby mógł przejść do odczytu tego, co mu wpiszesz poniżej
								await pipeIn.ReadLineAsync(stopToken); dataToRead = false;
							}

							//Wyślij ten wyjątek do Klienta:
							var status = Program.State.AsString();
							Program.State.Set(ServicesState.READ, _logger, request);
							await pipeOut.WriteLineAsync(ex.ToJson(status).AsSingleLine());

							//Podsumuj sprawę w logu:
							_logger?.LogInformation("Canceled processing request '{request}'\n", request);

							//..i zacznij kolejny obrót tej pętli!
						}		
				}
				else
					canContinue = false;
			}

			//A tu jesteś tylko wtedy, gdy sam zamknąłeś pętlę while.
			Program.State.Set(ServicesState.EXIT, _logger); //dla porządku, aby przypadkiem Indicator nam czegoś nie wpisał...

			Program.DisposeNamedPipeReader (ref pipeIn, _logger);
			Program.DisposeNamedPipeWriter (ref pipeOut, _logger);

			_hostLifetime.StopApplication();

			_logger?.LogDebug("Service stopped");
		}
	}
}
