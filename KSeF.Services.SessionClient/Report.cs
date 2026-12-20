using System.Text;

namespace KSeF.Services.SessionClient
{
	//Plik z wynikami. Linia: <OK|ZLE|INFO> [Tab] <nazwa> [Tab] <szczegóły>
	//Do chwili zakończenia pracy ma rozszerzenie .tmp: pojawienie się właściwego pliku oznacza, że wyniki są kompletne
	internal sealed class Report(string path)
	{
		private readonly string _temporary = path + ".tmp";

		public void Ok(string name, string details = "") => Add("OK", name, details);
		public void Error(string name, string details) => Add("ZLE", name, details);
		public void Info(string name, string details) => Add("INFO", name, details);

		public void Complete() => File.Move(_temporary, path, true);

		//Zapisujemy od razu każdą linię: częściowe wyniki przydadzą się, gdyby program się zawiesił
		private void Add(string status, string name, string details)
			=> File.AppendAllText(_temporary, $"{status}\t{name}\t{details.ReplaceLineEndings(" ").Replace('\t', ' ')}\r\n", Encoding.UTF8);
	}
}
