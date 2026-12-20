using System.Text.Json;

namespace KSeF.Services.Tests
{
	//Testy żądania ListSubjectInvoices.
	//Nie zakładają, jakie faktury są w KSeF: to wspólne środowisko TEST, w którym każdy może je dodawać.
	[Collection(KsefCollection.NAME)]
	public class InvoiceListTests(KsefSession session)
	{
		private const int PAGE_SIZE = 10; //najmniejsza, na którą pozwala KSeF
		private const int PERIOD = 2; //z ilu ostatnich dni pobierać faktury (w kontekście testowym jest ich bardzo dużo)

		//Dwie kolejne strony listy: poprawna struktura, a na drugiej stronie są inne faktury niż na pierwszej
		[Theory]
		[InlineData("Subject1")] //sprzedawca
		[InlineData("Subject2")] //nabywca
		public async Task ListInvoices(string subjectType)
		{
			var to = DateTimeOffset.UtcNow; //stały koniec zakresu: nowe faktury nie zmienią podziału na strony
			var first = await GetPageAsync(subjectType, to.AddDays(-PERIOD), to, 0);
			var numbers = GetNumbers(first);
			Assert.InRange(numbers.Count, 0, PAGE_SIZE);
			Assert.NotEqual(JsonValueKind.Null, first.GetProperty("permanentStorageHwmDate").ValueKind);

			if (first.GetProperty("hasMore").GetBoolean())
			{
				Assert.Equal(PAGE_SIZE, numbers.Count);
				var next = GetNumbers(await GetPageAsync(subjectType, to.AddDays(-PERIOD), to, 1));
				Assert.NotEmpty(next);
				Assert.Empty(numbers.Intersect(next));
			}
		}

		//Zakres dat dłuższy od dozwolonego (100 dni): Klient ma otrzymać błąd, a program działać dalej
		[Fact]
		public async Task RejectTooLongPeriod()
		{
			var to = DateTimeOffset.UtcNow;
			await Assert.ThrowsAsync<ServicesException>(() => GetPageAsync("Subject1", to.AddDays(-200), to, 0));
			Assert.NotEmpty(await session.GetAccessTokenAsync());
			await GetPageAsync("Subject1", to.AddDays(-1), to, 0);
		}

		//Nieznana wartość argumentu: komunikat ma wskazywać pole, którego dotyczy
		[Fact]
		public async Task RejectUnknownSubject()
		{
			var to = DateTimeOffset.UtcNow;
			var error = await Assert.ThrowsAsync<ServicesException>(() => GetPageAsync("Subject4", to.AddDays(-1), to, 0));
			Assert.Contains("'filters.subjectType'", error.Message);
		}

		private async Task<JsonElement> GetPageAsync(string subjectType, DateTimeOffset from, DateTimeOffset to, int pageOffset)
		{
			return await session.Client.SendAsync("ListSubjectInvoices", new
			{
				filters = new { subjectType, dateRange = new { dateType = "PermanentStorage", from, to } },
				pageOffset,
				pageSize = PAGE_SIZE,
				accessToken = await session.GetAccessTokenAsync()
			});
		}

		//Zwraca numery KSeF faktur z podanej strony
		private static List<string> GetNumbers(JsonElement page)
		{
			return [.. page.GetProperty("invoices").EnumerateArray().Select(i => i.GetProperty("ksefNumber").GetString()!)];
		}
	}
}
