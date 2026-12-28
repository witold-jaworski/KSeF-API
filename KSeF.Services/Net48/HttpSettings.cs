using System.Net;

namespace KSeF.Services.Net48
{
	//Ustawienia HTTP, dzięki którym klasy .NET Framework zachowują się tak, jak HttpClient z .NET 9
	internal static class HttpSettings
	{
		//Wywołaj przed pierwszym żądaniem HTTP
		public static void Apply()
		{
			ServicePointManager.Expect100Continue = false; //nie wysyłaj samych nagłówków POST, aby czekać na zgodę serwera na przesłanie treści
			ServicePointManager.DefaultConnectionLimit = int.MaxValue; //domyślnie: tylko 2 jednoczesne połączenia
			//Serwer proxy podany w zmiennych środowiskowych ma pierwszeństwo przed ustawieniami Windows:
			if (EnvironmentProxy.TryCreate() is { } proxy) WebRequest.DefaultWebProxy = proxy;
		}

		//Proxy ze zmiennych środowiskowych HTTP_PROXY, HTTPS_PROXY, ALL_PROXY, z wyjątkami podanymi w NO_PROXY
		private sealed class EnvironmentProxy(Uri? http, Uri? https, string[] bypass) : IWebProxy
		{
			public ICredentials? Credentials { get; set; }

			public static EnvironmentProxy? TryCreate()
			{
				var all = Read("ALL_PROXY");
				Uri? http = Read("HTTP_PROXY") ?? all, https = Read("HTTPS_PROXY") ?? all;
				if (http == null && https == null) return null;
				var bypass = (Environment.GetEnvironmentVariable("NO_PROXY") ?? "").Split(',').Select(h => h.Trim()).Where(h => h != "").ToArray();
				var result = new EnvironmentProxy(http, https, bypass);
				//Użytkownik i hasło mogą być podane w adresie: http://użytkownik:hasło@serwer:port
				var cache = new CredentialCache();
				foreach (var proxy in new[] { http, https }.Where(p => p?.UserInfo is { Length: > 0 }).Distinct())
				{
					var user = proxy!.UserInfo.Split([':'], 2).Select(Uri.UnescapeDataString).ToArray();
					cache.Add(proxy, "Basic", new NetworkCredential(user[0], user.Length > 1 ? user[1] : ""));
					result.Credentials = cache;
				}
				return result;
			}

			private static Uri? Read(string name)
			{
				var text = Environment.GetEnvironmentVariable(name);
				if (string.IsNullOrWhiteSpace(text)) return null;
				return Uri.TryCreate(text.Contains("://") ? text : "http://" + text, UriKind.Absolute, out var uri) ? uri : null;
			}

			public Uri? GetProxy(Uri destination) => destination.Scheme == Uri.UriSchemeHttps ? https : http;

			public bool IsBypassed(Uri host) => GetProxy(host) == null || host.IsLoopback
				|| bypass.Any(b => b == "*" || (b[0] == '.' ? host.Host.EndsWith(b, StringComparison.OrdinalIgnoreCase)
															: host.Host.Equals(b, StringComparison.OrdinalIgnoreCase)));
		}
	}
}
