using System.Text.Json.Nodes;

namespace KSeF.Services.Tests.Connector
{
	//Błędy, które wystąpiły w dziennikach Connectora (scenariusz S9).
	//Po każdym z nich program ma działać dalej. Wartość "hResult" staje się w Connectorze numerem błędu (Err.Number).
	[Collection(KsefCollection.NAME)]
	public class ErrorTests
	{
		[Fact]
		public void MissingInvoiceFile()
		{
			var file = Path.Combine(ConnectorSettings.NewFolder("Błędy"), "Brakująca.xml");
			using var session = new ConnectorSession(offline: true);
			var error = Assert.Throws<ConnectorException>(() => session.Invoke("#GetInvoiceQrLink", new() { ["invoiceFile"] = file }));
			Assert.Equal("System.IO.FileNotFoundException", error.InternalType);
			Assert.Equal("80070002", error.ErrorCode);
			Assert.Contains(file, error.Description);
			AssertStillWorks(session);
		}

		//Okres dłuższy niż 3 miesiące. Komunikat KSeF zawiera polskie litery
		[Fact]
		public void TooLongPeriod()
		{
			using var session = new ConnectorSession();
			var error = Assert.Throws<ConnectorException>(() => SubmitInvoicesRequest(session, ReceiveTests.Filters("Subject2",
																	DateTimeOffset.Now.AddDays(-120), DateTimeOffset.Now)));
			Assert.Equal("KSeF.Client.Core.Exceptions.KsefApiException", error.InternalType);
			Assert.Equal("80131500", error.ErrorCode);
			Assert.Contains("21405: Błąd walidacji danych wejściowych", error.Description);
			AssertStillWorks(session);
		}

		//Pusta data końcowa: przesyłały ją starsze wersje Connectora dla drugiej strony ListSubjectInvoices
		[Fact]
		public void EmptyEndDate()
		{
			var filters = ReceiveTests.Filters("Subject2", DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now);
			filters["dateRange"]!["to"] = "";
			using var session = new ConnectorSession();
			var error = Assert.Throws<ConnectorException>(() =>
								session.Invoke("ListSubjectInvoices", new() { ["filters"] = filters, ["pageOffset"] = 1 }, addToken: true));
			Assert.Equal("System.InvalidOperationException", error.InternalType);
			Assert.Equal("80131509", error.ErrorCode);
			Assert.Contains("filters.dateRange.to", error.Description);
			AssertStillWorks(session);
		}

		[Fact]
		public void InvalidToken()
		{
			using var session = new ConnectorSession();
			var error = Assert.Throws<ConnectorException>(() => session.Invoke("GetInvoicesRequestStatus",
								new() { ["referenceNumber"] = "20261208-EH-0000000000-0000000000-00", ["accessToken"] = "abc.def.ghi" }));
			Assert.Equal("KSeF.Client.Core.Exceptions.KsefApiException", error.InternalType);
			Assert.Contains("Wymagane jest uwierzytelnienie", error.Description); //odpowiedź HTTP 401
			AssertStillWorks(session);
		}

		//Brak połączenia z KSeF: program korzysta z proxy, którego nie ma
		[Fact]
		public void NoConnection()
		{
			using (var session = new ConnectorSession()) session.Client.Stop(); //ten przebieg zapisuje klucze publiczne KSeF
			using var client = ConnectorClient.Start(offline: false, ("HTTPS_PROXY", "http://127.0.0.1:9"), ("NO_PROXY", ""));
			var error = Assert.Throws<ConnectorException>(() => client.Send("GetAuthChallenge"));
			Assert.Equal("System.Net.Http.HttpRequestException", error.InternalType);
			Assert.Equal("VGVzdA==", client.Send("#ToBase64", new() { ["text"] = "Test" })["base64"]!.GetValue<string>());
			Assert.True(client.Stop());
		}

		private static JsonNode SubmitInvoicesRequest(ConnectorSession session, JsonObject filters) =>
								session.Invoke("SubmitInvoicesRequest", new() { ["filters"] = filters }, addToken: true);

		private static void AssertStillWorks(ConnectorSession session)
		{
			Assert.Equal("Zażółć", session.FromBase64(session.ToBase64("Zażółć")));
			Assert.True(session.Client.Stop());
		}
	}
}
