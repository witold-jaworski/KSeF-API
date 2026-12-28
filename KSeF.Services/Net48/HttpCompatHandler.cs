using System.Net;
using Microsoft.Extensions.Http;

namespace KSeF.Services.Net48
{
	//Uzupełnia HttpClient z .NET Framework o dwa zachowania z .NET 9:
	//1. Zgłasza żądania i odpowiedzi klasie HttpRequestsObserver. W .NET 9 robi to wewnętrzna klasa DiagnosticsHandler,
	//   więc ten handler wysyła zdarzenia o takich samych nazwach i danych.
	//2. W błędach połączenia podaje rzeczywistą przyczynę i jej kod (HResult), a nie tylko "An error occurred while sending the request".
	internal sealed class HttpCompatHandler : DelegatingHandler
	{
		//Dane zdarzeń (nazwy właściwości - jak w .NET 9)
		internal sealed class ActivityStartData(HttpRequestMessage request)
		{
			public HttpRequestMessage Request { get; } = request;
		}
		internal sealed class ActivityStopData(HttpResponseMessage? response)
		{
			public HttpResponseMessage? Response { get; } = response;
		}

		private const string START = "System.Net.Http.HttpRequestOut.Start";
		private const string STOP = "System.Net.Http.HttpRequestOut.Stop";
		private const int E_FAIL = unchecked((int)0x80004005); //w .NET 9 to kod wszystkich błędów sieci (SocketException)
		private static readonly DiagnosticListener _listener = new("HttpHandlerDiagnosticListener");

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
		{
			HttpResponseMessage? response = null;
			if (_listener.IsEnabled()) _listener.Write(START, new ActivityStartData(request));
			try
			{
				response = await base.SendAsync(request, cancel).ConfigureAwait(false);
				return response;
			}
			catch (HttpRequestException ex) when (ex.InnerException is WebException web)
			{
				throw Translate(web, request.RequestUri);
			}
			finally { if (_listener.IsEnabled()) _listener.Write(STOP, new ActivityStopData(response)); }
		}

		//Tworzy wyjątek taki, jaki zgłosiłby .NET 9: z opisem i kodem błędu, który był przyczyną (np. SocketException)
		private static HttpRequestException Translate(WebException ex, Uri url)
		{
			var cause = ex.GetBaseException();
			var result = new HttpRequestException($"{cause.Message} ({url.Authority})", cause);
			//W .NET Framework tej właściwości nie można zmienić spoza klasy pochodnej, a typ wyjątku widzi Klient (internalType):
			typeof(Exception).GetProperty(nameof(Exception.HResult))!.SetValue(result, cause is WebException ? E_FAIL : cause.HResult);
			return result;
		}

		//Dodaje ten handler do wszystkich klientów z IHttpClientFactory. Wywołaj po zarejestrowaniu klientów:
		//wtedy będzie ostatni, i odnotuje tylko to, co rzeczywiście zostało wysłane.
		public static void AddToAllClients(IServiceCollection services)
			=> services.ConfigureAll<HttpClientFactoryOptions>(options =>
					options.HttpMessageHandlerBuilderActions.Add(builder => builder.AdditionalHandlers.Add(new HttpCompatHandler())));
	}
}
