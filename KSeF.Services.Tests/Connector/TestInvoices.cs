using System.Text;
using System.Xml.Linq;

namespace KSeF.Services.Tests.Connector
{
	//Tworzy fikcyjne faktury sprzedaży kontekstu testowego.
	//Wzorem są faktury zakupu pobrane z KSeF TEST: program zamienia w nich miejscami sprzedawcę (Podmiot1) i nabywcę (Podmiot2)
	internal static class TestInvoices
	{
		private const int SOURCES = 5; //tyle faktur zakupu przechowywać jako wzory
		private static readonly XNamespace _ns = "http://crd.gov.pl/wzor/2025/06/25/13775/"; //FA(3)
		private static int _counter;

		//Zapisuje nową fakturę. Zwraca ścieżkę do jej pliku
		//Argumenty:
		//	session:	działający przebieg (potrzebny, gdy trzeba pobrać nowe wzory)
		//	folder:		folder na plik faktury
		//	name:		nazwa pliku, bez rozszerzenia
		public static string Create(ConnectorSession session, string folder, string name)
		{
			var sources = GetSources(session);
			var invoice = XDocument.Load(sources[_counter % sources.Length]);
			var root = invoice.Root!;
			var seller = root.Element(_ns + "Podmiot1")!;
			var buyer = root.Element(_ns + "Podmiot2")!;

			//Kolejność elementów - wg FA(3).xsd. Pomijam te, które mogą wystąpić tylko u jednej ze stron (oprócz obowiązkowych JST i GV):
			seller.ReplaceWith(new XElement(_ns + "Podmiot1", Identity(buyer), Address(buyer) ?? Address(seller)));
			buyer.ReplaceWith(new XElement(_ns + "Podmiot2", Identity(seller), Address(seller), buyer.Element(_ns + "JST"), buyer.Element(_ns + "GV")));

			var content = root.Element(_ns + "Fa")!;
			content.Element(_ns + "P_1")!.Value = DateTime.Today.ToString("yyyy-MM-dd");
			content.Element(_ns + "P_2")!.Value = $"KST/{DateTime.Now:yyyyMMdd-HHmmssfff}/{Interlocked.Increment(ref _counter)}";

			return Save(invoice, Path.Combine(folder, name + ".xml"));
		}

		//Wprowadza do faktury błąd, przez który KSeF ją odrzuci. Zwraca poprawną treść pliku
		public static byte[] Spoil(string path)
		{
			var original = File.ReadAllBytes(path);
			var invoice = XDocument.Load(path);
			invoice.Root!.Element(_ns + "Fa")!.Element(_ns + "RodzajFaktury")!.Value = "???";
			Save(invoice, path);
			return original;
		}

		//Zwraca wartość pola z sekcji <Fa>
		public static string GetField(string path, string name) => XDocument.Load(path).Root!.Element(_ns + "Fa")!.Element(_ns + name)!.Value;

		private static string Save(XDocument invoice, string path)
		{
			using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			invoice.Save(writer);
			return path;
		}

		private static XElement Identity(XElement subject)
		{
			var data = subject.Element(_ns + "DaneIdentyfikacyjne")!;
			return new(data.Name, data.Element(_ns + "NIP"), data.Element(_ns + "Nazwa"));
		}

		private static XElement? Address(XElement subject) => subject.Element(_ns + "Adres");

		//Zwraca pliki z wzorami. Gdy ich nie ma - pobiera je z KSeF
		private static string[] GetSources(ConnectorSession session)
		{
			Directory.CreateDirectory(ConnectorSettings.InvoicesFolder);
			var files = Directory.GetFiles(ConnectorSettings.InvoicesFolder, "*.xml");
			if (files.Length > 0) return files;

			var now = DateTimeOffset.Now;
			foreach (var days in new[] { 1, 7, 30, 80 })
			{
				var page = session.Invoke("ListSubjectInvoices", new() { ["filters"] = ReceiveTests.Filters("Subject2", now.AddDays(-days), now) }, addToken: true);
				//Tylko zwykłe faktury FA(3), każda od innego sprzedawcy:
				var numbers = page["invoices"]!.AsArray()
					.Where(i => i!["invoiceType"]!.GetValue<string>() == "Vat" && i["formCode"]!["systemCode"]!.GetValue<string>() == "FA (3)"
							&& !i["isSelfInvoicing"]!.GetValue<bool>() && !i["hasAttachment"]!.GetValue<bool>())
					.DistinctBy(i => i!["seller"]!["nip"]!.GetValue<string>())
					.Select(i => i!["ksefNumber"]!.GetValue<string>());
				foreach (var number in numbers)
				{
					var file = Path.Combine(ConnectorSettings.InvoicesFolder, number + ".xml");
					session.Invoke("GetInvoice", new() { ["ksefNumber"] = number, ["dstFile"] = file }, addToken: true);
					if (!IsSuitable(XDocument.Load(file))) File.Delete(file);
					files = Directory.GetFiles(ConnectorSettings.InvoicesFolder, "*.xml");
					if (files.Length == SOURCES) return files;
				}
				if (files.Length > 0) return files;
			}
			throw new InvalidOperationException("There are no suitable purchase invoices in KSeF TEST");
		}

		//Po zamianie stron faktura musi nadal być poprawna, więc odrzucam te, w których występują inne podmioty lub nietypowe dane
		private static bool IsSuitable(XDocument invoice)
		{
			var root = invoice.Root!;
			if (root.Name.Namespace != _ns) return false;
			if (new[] { "Podmiot3", "PodmiotUpowazniony", "Zalacznik" }.Any(name => root.Element(_ns + name) != null)) return false;
			return new[] { "Podmiot1", "Podmiot2" }.All(name =>
				root.Element(_ns + name)!.Element(_ns + "DaneIdentyfikacyjne") is { } data
				&& data.Element(_ns + "NIP") != null && data.Element(_ns + "Nazwa") != null);
		}
	}
}
