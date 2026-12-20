using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KSeF.Services.Tests.Connector
{
	//Pobieranie faktur (ReceiveInvoices): paczkami (scenariusz S4) i "jedna po drugiej" (S10)
	[Collection(KsefCollection.NAME)]
	public class ReceiveTests
	{
		private static readonly TimeSpan PACKAGE_TIMEOUT = TimeSpan.FromMinutes(5);

		//Incoming:BatchMode = true
		//Argumenty:
		//	backward:	0: najnowsze faktury, > 0: powtórne pobranie faktur sprzed tylu dni
		[Theory]
		[InlineData("Subject1", 0)]
		[InlineData("Subject2", 0)]
		[InlineData("Subject3", 0)]
		[InlineData("Subject2", 1)]
		public void DownloadPackage(string subject, int backward)
		{
			var folder = ConnectorSettings.NewFolder($"Paczka {subject}-{backward}") + @"\"; //Connector podaje foldery zakończone ukośnikiem
			var to = DateTimeOffset.Now.AddDays(-backward);
			using var session = new ConnectorSession();

			var request = session.Invoke("SubmitInvoicesRequest", new() { ["filters"] = Filters(subject, to.AddHours(-1), to) }, addToken: true);
			var status = session.WaitFor("GetInvoicesRequestStatus",
								() => new() { ["referenceNumber"] = request["referenceNumber"]!.GetValue<string>() }, PACKAGE_TIMEOUT);
			Assert.Equal(200, status["status"]!["code"]!.GetValue<int>());
			var package = status["package"]!;
			Assert.Equal(JsonValueKind.String, package["permanentStorageHwmDate"]!.GetValueKind());
			var count = package["invoiceCount"]!.GetValue<int>();

			if (count > 0) //Connector nie pobiera pustych paczek
			{
				//"encryption" i "package" są przekazywane tak, jak zostały otrzymane
				var result = session.Invoke("DownloadInvoices", new()
				{
					["dstFolder"] = folder,
					["encryption"] = request["encryption"]!.DeepClone(),
					["package"] = package.DeepClone()
				});
				var invoices = result["invoices"]!.AsArray();
				Assert.Equal(package["isTruncated"]!.GetValue<bool>(), result["isTruncated"]!.GetValue<bool>());
				Assert.Equal(count, invoices.Count);
				Assert.Equal(count, Directory.GetFiles(folder, "*.xml").Length);
				foreach (var invoice in invoices) CheckInvoice(invoice!, folder);

				if (subject == "Subject2") CreateQrLink(session, invoices[0]!, folder);
			}
			Assert.True(session.Client.Stop());
		}

		//Incoming:BatchMode = false
		[Fact]
		public void DownloadOneByOne()
		{
			const int PAGE_SIZE = 250; //domyślna: Connector jej nie podaje
			var folder = ConnectorSettings.NewFolder("Pojedynczo") + @"\";
			using var session = new ConnectorSession();

			//Okres, w którym jest więcej faktur niż mieści jedna strona:
			JsonObject filters = [];
			JsonNode first = filters;
			foreach (var days in new[] { 1, 7, 30, 80 })
			{
				filters = Filters("Subject2", DateTimeOffset.Now.AddDays(-days), DateTimeOffset.Now);
				first = session.Invoke("ListSubjectInvoices", new() { ["filters"] = filters.DeepClone() }, addToken: true);
				if (first["hasMore"]!.GetValue<bool>()) break;
			}
			Assert.True(first["hasMore"]!.GetValue<bool>());
			Assert.False(string.IsNullOrEmpty(first["permanentStorageHwmDate"]?.GetValue<string>()));
			Assert.Equal(PAGE_SIZE, first["invoices"]!.AsArray().Count);

			var second = session.Invoke("ListSubjectInvoices", new() { ["filters"] = filters.DeepClone(), ["pageOffset"] = 1 }, addToken: true);
			var numbers = Numbers(second);
			Assert.NotEmpty(numbers);
			Assert.Empty(numbers.Intersect(Numbers(first)));

			foreach (var invoice in new[] { first["invoices"]![0]!, second["invoices"]![0]! })
			{
				var number = invoice["ksefNumber"]!.GetValue<string>();
				var file = folder + number + ".xml";
				var result = session.Invoke("GetInvoice", new() { ["ksefNumber"] = number, ["dstFile"] = file }, addToken: true);
				Assert.Equal(file, result["invoiceFile"]!.GetValue<string>()); //Connector porównuje te ścieżki
				CheckInvoice(invoice, folder);
				CreateQrLink(session, invoice, folder);
			}
			Assert.True(session.Client.Stop());
		}

		//Filtr, jaki przesyła Connector
		internal static JsonObject Filters(string subject, DateTimeOffset from, DateTimeOffset to) => new()
		{
			["subjectType"] = subject,
			["dateRange"] = new JsonObject()
			{
				["dateType"] = "PermanentStorage",
				["from"] = ConnectorSettings.ToApiTime(from),
				["restrictToPermanentStorageHwmDate"] = true,
				["to"] = ConnectorSettings.ToApiTime(to)
			}
		};

		private static List<string> Numbers(JsonNode page) => [.. page["invoices"]!.AsArray().Select(i => i!["ksefNumber"]!.GetValue<string>())];

		//Sprawdza pobrany plik oraz metadane, które Connector zapisuje w tablicy [Rep:Invoices]
		private static void CheckInvoice(JsonNode invoice, string folder)
		{
			var file = Path.Combine(folder, invoice["ksefNumber"]!.GetValue<string>() + ".xml");
			Assert.Equal(invoice["invoiceHash"]!.GetValue<string>(), Convert.ToBase64String(SHA256.HashData(File.ReadAllBytes(file))));
			Assert.NotNull(invoice["invoiceNumber"]);
			foreach (var field in new[] { "issueDate", "invoicingDate", "acquisitionDate", "permanentStorageDate" })
				Assert.True(DateTimeOffset.TryParse(invoice[field]!.GetValue<string>(), out _), field);
			foreach (var field in new[] { "netAmount", "vatAmount", "grossAmount" })
				Assert.Equal(JsonValueKind.Number, invoice[field]!.GetValueKind());
			foreach (var field in new[] { "currency", "invoicingMode", "invoiceType" })
				Assert.Equal(JsonValueKind.String, invoice[field]!.GetValueKind());
			Assert.NotNull(invoice["seller"]!["nip"]);
			Assert.NotNull(invoice["buyer"]!["identifier"]!["type"]);
			Assert.NotNull(invoice["formCode"]!["systemCode"]);
		}

		private static void CreateQrLink(ConnectorSession session, JsonNode invoice, string folder)
		{
			var file = Path.Combine(folder, invoice["ksefNumber"]!.GetValue<string>() + ".xml");
			var link = session.Invoke("#GetInvoiceQrLink", new() { ["invoiceFile"] = file })["linkUrl"]!.GetValue<string>();
			var hash = invoice["invoiceHash"]!.GetValue<string>().TrimEnd('=').Replace('+', '-').Replace('/', '_');
			Assert.Contains($"/invoice/{invoice["seller"]!["nip"]}/", link);
			Assert.EndsWith("/" + hash, link);
		}
	}
}
