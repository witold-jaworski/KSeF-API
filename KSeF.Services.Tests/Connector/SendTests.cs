using System.Diagnostics;
using System.Text.Json.Nodes;

namespace KSeF.Services.Tests.Connector
{
	//Sesja interaktywna, wspólna dla testów z klasy SendTests: dwie zwykłe faktury, jedna offline, i jedna offline z błędem.
	//UWAGA: każde uruchomienie wysyła do KSeF TEST nowe faktury. Nie można ich potem usunąć.
	public sealed class SentInvoices : IDisposable
	{
		public const string FORMAT = """{"systemCode": "FA (3)", "schemaVersion": "1-0E", "value": "FA" }"""; //Outgoing:FormCode
		public const int FIRST = 0, SECOND = 1, OFFLINE = 2, REJECTED = 3; //indeksy w poniższych listach
		private static readonly TimeSpan SESSION_TIMEOUT = TimeSpan.FromMinutes(5);

		public string Folder { get; } = ConnectorSettings.NewFolder("Sesja interaktywna");
		public ConnectorSession Session { get; } = new();
		public List<string> Files { get; } = [];
		public string ReferenceNumber { get; }
		public JsonNode Status { get; }
		public List<JsonNode> Invoices { get; }	//rezultaty GetSessionInvoice
		public byte[] Corrected { get; }		//poprawna treść faktury z błędem

		public SentInvoices()
		{
			foreach (var name in new[] { "Sprzedaż żółta 1", "Sprzedaż żółta 2", "Offline 3", "Offline z błędem 4" })
				Files.Add(TestInvoices.Create(Session, Folder, name));
			Corrected = TestInvoices.Spoil(Files[REJECTED]);

			(ReferenceNumber, Status, Invoices) = Send(Session, Folder, [.. Files.Select((file, i) => (file, i >= OFFLINE, (string?)null))]);
		}

		public void Dispose() => Session.Dispose();

		//Wysyła faktury w sesji interaktywnej (por. Stp_SendInvoices.Interactive, Stp_AssessInvoices.ByInvoice)
		//Argumenty:
		//	session:	działający przebieg
		//	folder:		folder na UPO sesji
		//	invoices:	ścieżki plików, flagi offline i skróty korygowanych faktur
		//Zwraca numer i status sesji, oraz rezultaty GetSessionInvoice dla każdej z faktur
		public static (string ReferenceNumber, JsonNode Status, List<JsonNode> Invoices) Send(ConnectorSession session, string folder,
																			(string File, bool Offline, string? CorrectedHash)[] invoices)
		{
			var opened = session.Invoke("OpenOnlineSession", new() { ["invoiceFormat"] = JsonNode.Parse(FORMAT) }, addToken: true);
			var referenceNumber = opened["referenceNumber"]!.GetValue<string>();
			List<string> sent = [];
			foreach (var (file, offline, correctedHash) in invoices)
			{
				var request = new JsonObject() { ["invoiceFile"] = file };
				if (offline) request["offlineMode"] = true;
				if (correctedHash != null) request["hashOfCorrectedInvoice"] = correctedHash;
				request["referenceNumber"] = referenceNumber;
				request["encryption"] = opened["encryption"]!.DeepClone();
				var result = session.Invoke("SendOnlineSessionInvoice", request, addToken: true);
				Assert.Equal(InvoiceHash(file), result["invoiceHash"]!.GetValue<string>());
				sent.Add(result["invoiceReferenceNumber"]!.GetValue<string>());
			}
			var status = CloseSession(session, referenceNumber, "CloseOnlineSession", Path.Combine(folder, referenceNumber + ".xml"));
			return (referenceNumber, status, [.. sent.Select(number => session.Invoke("GetSessionInvoice",
								new() { ["referenceNumber"] = referenceNumber, ["invoiceReferenceNumber"] = number }, addToken: true))]);
		}

		//Zamyka sesję i czeka na jej przetworzenie. Zwraca końcowy status (por. Stp_SendInvoices.CloseSession)
		public static JsonNode CloseSession(ConnectorSession session, string referenceNumber, string request, string upoFile)
		{
			var status = session.Invoke("GetSessionStatus", new() { ["referenceNumber"] = referenceNumber }, addToken: true);
			Assert.InRange(status["status"]!["code"]!.GetValue<int>(), 100, 199);
			session.Invoke(request, new() { ["referenceNumber"] = referenceNumber }, addToken: true);
			return session.WaitFor("GetSessionStatus", () => new() { ["referenceNumber"] = referenceNumber, ["saveUpoAs"] = upoFile }, SESSION_TIMEOUT);
		}

		public static string InvoiceHash(string file) => Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
	}

	//Wysyłanie faktur sprzedaży (SendInvoices) i identyfikatory zbiorcze płatności (scenariusze S5, S6, S8)
	[Collection(KsefCollection.NAME)]
	public class SendTests(SentInvoices sent) : IClassFixture<SentInvoices>
	{
		private const int ACCEPTED = 200, DUPLICATE = 440;
		private static readonly TimeSpan STORAGE_TIMEOUT = TimeSpan.FromMinutes(2);

		//Przyjęte i odrzucone faktury, UPO sesji, linki dla kodów QR
		[Fact]
		public void SendInteractive()
		{
			Assert.Equal(ACCEPTED, Code(sent.Status));
			Assert.Equal(4, sent.Status["invoiceCount"]!.GetValue<int>());
			Assert.Equal(3, sent.Status["successfulInvoiceCount"]!.GetValue<int>());
			Assert.Equal(1, sent.Status["failedInvoiceCount"]!.GetValue<int>());
			var upo = File.ReadAllText(Path.Combine(sent.Folder, sent.ReferenceNumber + ".xml"));

			for (int i = SentInvoices.FIRST; i < SentInvoices.REJECTED; i++)
			{
				var invoice = sent.Invoices[i];
				Assert.True(ACCEPTED == Code(invoice), invoice.ToJsonString());
				Assert.Equal(TestInvoices.GetField(sent.Files[i], "P_2"), invoice["invoiceNumber"]!.GetValue<string>());
				Assert.Equal(i + 1, invoice["ordinalNumber"]!.GetValue<int>());
				Assert.Equal(i == SentInvoices.OFFLINE ? "Offline" : "Online", invoice["invoicingMode"]!.GetValue<string>());
				Assert.NotNull(invoice["acquisitionDate"]);
				Assert.Contains(KsefNumber(invoice), upo);
				var link = sent.Session.Invoke("#GetInvoiceQrLink", new() { ["invoiceFile"] = sent.Files[i] })["linkUrl"]!.GetValue<string>();
				Assert.Contains($"/invoice/{TestSettings.NIP}/{DateTime.Today:dd-MM-yyyy}/", link);
			}
			var rejected = sent.Invoices[SentInvoices.REJECTED];
			Assert.Contains(Code(rejected), new[] { 430, 450 });
			Assert.NotEmpty(rejected["status"]!["details"]!.AsArray());
			Assert.Null(rejected["ksefNumber"]);
		}

		//Korekta techniczna: poprawiona wersja odrzuconej faktury offline
		[Fact]
		public void SendTechnicalCorrection()
		{
			var file = Path.Combine(ConnectorSettings.NewFolder("Korekta techniczna"), Path.GetFileName(sent.Files[SentInvoices.REJECTED]));
			File.WriteAllBytes(file, sent.Corrected);
			var (_, _, invoices) = SentInvoices.Send(sent.Session, Path.GetDirectoryName(file)!,
													[(file, true, sent.Invoices[SentInvoices.REJECTED]["invoiceHash"]!.GetValue<string>())]);
			Assert.True(ACCEPTED == Code(invoices[0]), invoices[0].ToJsonString());
		}

		//Powtórne wysłanie tej samej faktury: KSeF wskazuje oryginał, a Connector pobiera jego dane, XML i UPO (por. DuplicateToOriginal)
		[Fact]
		public void RecognizeDuplicate()
		{
			var folder = ConnectorSettings.NewFolder("Duplikat");
			var (_, _, invoices) = SentInvoices.Send(sent.Session, folder, [(sent.Files[SentInvoices.FIRST], false, null)]);
			Assert.True(DUPLICATE == Code(invoices[0]), invoices[0].ToJsonString());
			var extensions = invoices[0]["status"]!["extensions"]!;
			var ksefNumber = extensions["originalKsefNumber"]!.GetValue<string>();
			Assert.Equal(KsefNumber(sent.Invoices[SentInvoices.FIRST]), ksefNumber);
			Assert.Equal(sent.ReferenceNumber, extensions["originalSessionReferenceNumber"]!.GetValue<string>());

			var list = sent.Session.Invoke("ListSessionInvoices", new() { ["referenceNumber"] = sent.ReferenceNumber }, addToken: true);
			Assert.Equal(sent.Invoices.Count, list["invoices"]!.AsArray().Count);
			var original = list["invoices"]!.AsArray().First(i => i!["ksefNumber"]?.GetValue<string>() == ksefNumber)!;

			var file = Path.Combine(folder, "oryginał.xml");
			Assert.Equal(file, sent.Session.Invoke("GetInvoice",
								new() { ["ksefNumber"] = ksefNumber, ["dstFile"] = file }, addToken: true)["invoiceFile"]!.GetValue<string>());
			Assert.Equal(File.ReadAllBytes(sent.Files[SentInvoices.FIRST]), File.ReadAllBytes(file));

			var upoFile = Path.Combine(folder, "oryginał.upo.xml");
			Assert.Equal(upoFile, sent.Session.Invoke("GetSessionInvoiceUpo", new()
			{
				["referenceNumber"] = sent.ReferenceNumber,
				["invoiceReferenceNumber"] = original["referenceNumber"]!.GetValue<string>(),
				["dstFile"] = upoFile
			}, addToken: true)["upoFile"]!.GetValue<string>());
			Assert.Contains(ksefNumber, File.ReadAllText(upoFile));
		}

		//Sesja wsadowa (Outgoing:BatchMode = true)
		[Fact]
		public void SendBatch()
		{
			var folder = ConnectorSettings.NewFolder("Sesja wsadowa") + @"\";
			var upoFolder = ConnectorSettings.NewFolder("Sesja wsadowa UPO") + @"\";
			string[] files = [.. new[] { "Wysyłka żółta 1", "Wysyłka żółta 2" }.Select(name => TestInvoices.Create(sent.Session, folder, name))];

			var referenceNumber = sent.Session.Invoke("OpenBatchSession", new()
			{
				["invoiceFormat"] = JsonNode.Parse(SentInvoices.FORMAT),
				["srcFolder"] = folder,
				["files"] = new JsonArray([.. files.Select(f => (JsonNode)Path.GetFileName(f))])
			}, addToken: true)["referenceNumber"]!.GetValue<string>();
			var status = SentInvoices.CloseSession(sent.Session, referenceNumber, "CloseBatchSession", upoFolder + referenceNumber + ".xml");
			Assert.True(ACCEPTED == Code(status), status.ToJsonString());

			var invoices = sent.Session.Invoke("ListSessionInvoices",
								new() { ["referenceNumber"] = referenceNumber, ["saveUpoTo"] = upoFolder }, addToken: true)["invoices"]!.AsArray();
			var upo = File.ReadAllText(upoFolder + referenceNumber + ".xml");
			Assert.Equal(files.Length, invoices.Count);
			foreach (var invoice in invoices)
			{
				Assert.True(ACCEPTED == Code(invoice!), invoice!.ToJsonString());
				var file = files.Single(f => Path.GetFileName(f) == invoice["invoiceFileName"]!.GetValue<string>());
				Assert.Equal(TestInvoices.GetField(file, "P_2"), invoice["invoiceNumber"]!.GetValue<string>());
				Assert.Equal(SentInvoices.InvoiceHash(file), invoice["invoiceHash"]!.GetValue<string>());
				Assert.Contains(KsefNumber(invoice), upo);
			}
			Assert.Equal(1 + files.Length, Directory.GetFiles(upoFolder).Length); //UPO sesji i każdej faktury
		}

		//Identyfikator zbiorczy płatności (IZ): utworzenie i odczyt żądaniami ogólnymi
		//Connector zapisuje w polu "body" znaki specjalne i polskie litery jako: \" \/ \uXXXX
		[Theory]
		[InlineData("Opis faktury 2")]
		[InlineData("Płatność żółta")]
		[InlineData("Faktura 1/2")]
		[InlineData("d'Artagnan")]
		[InlineData("Umowa \"A\"")]
		[InlineData(@"Folder D:\nowy\u0142")]
		public void CreateCollectiveIdentifier(string description)
		{
			int[] indexes = [SentInvoices.FIRST, SentInvoices.SECOND];
			foreach (var i in indexes) WaitForStorage(sent.Invoices[i]);
			var identifier = sent.Session.Rest("collective-identifiers", new JsonObject()
			{
				["invoices"] = new JsonArray([.. indexes.Select(i => new JsonObject()
				{
					["ksefNumber"] = KsefNumber(sent.Invoices[i]),
					["payment"] = new JsonObject() { ["amount"] = 1.25m + i, ["currency"] = TestInvoices.GetField(sent.Files[i], "KodWaluty") },
					["description"] = description
				})])
			})["collectiveIdentifierNumber"]!.GetValue<string>();
			Assert.Equal(35, identifier.Length);

			var result = sent.Session.Rest("collective-identifiers/invoices?pageSize=500",
											new JsonObject() { ["collectiveIdentifierNumbers"] = new JsonArray(identifier) });
			var invoices = result["invoices"]!.AsArray();
			Assert.Equal(indexes.Length, invoices.Count);
			foreach (var i in indexes)
			{
				var invoice = invoices.Single(x => x!["ksefNumber"]!.GetValue<string>() == KsefNumber(sent.Invoices[i]))!;
				Assert.Equal(identifier, invoice["collectiveIdentifierNumber"]!.GetValue<string>());
				Assert.Equal(1.25m + i, invoice["payment"]!["amount"]!.GetValue<decimal>());
				Assert.Equal(description, invoice["description"]!.GetValue<string>());
			}
		}

		//Czeka na trwałe zapisanie faktury w KSeF. Dopiero wtedy można ją dodać do IZ (wcześniej: błąd 71001, "faktura nie istnieje")
		private void WaitForStorage(JsonNode invoice)
		{
			var watch = Stopwatch.StartNew();
			while (sent.Session.Invoke("GetSessionInvoice", new()
			{
				["referenceNumber"] = sent.ReferenceNumber,
				["invoiceReferenceNumber"] = invoice["referenceNumber"]!.GetValue<string>()
			}, addToken: true)["permanentStorageDate"] == null)
			{
				Assert.True(watch.Elapsed < STORAGE_TIMEOUT, "The invoice has not been stored in KSeF");
				Thread.Sleep(1000);
			}
		}

		private static int Code(JsonNode result) => result["status"]!["code"]!.GetValue<int>();

		private static string KsefNumber(JsonNode invoice) => invoice["ksefNumber"]!.GetValue<string>();
	}
}
