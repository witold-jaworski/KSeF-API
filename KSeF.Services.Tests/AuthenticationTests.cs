namespace KSeF.Services.Tests
{
	//Testy uwierzytelnienia w KSeF
	[Collection(KsefCollection.NAME)]
	public class AuthenticationTests(KsefSession session)
	{
		//Pełny proces: GetAuthChallenge -> SubmitXadesAuthRequest -> GetAuthStatus -> GetAccessTokens,
		//a na koniec sprawdzenie, że zapisanym refresh tokenem można uzyskać nowy token dostępowy (RefreshAccessToken).
		[Fact]
		public async Task AuthenticateWithCertificate()
		{
			var tokens = await session.AuthenticateAsync();

			var access = tokens.GetProperty("accessToken");
			var refresh = tokens.GetProperty("refreshToken");
			Assert.NotEmpty(access.GetProperty("token").GetString()!);
			Assert.NotEmpty(refresh.GetProperty("token").GetString()!);
			Assert.True(access.GetProperty("validUntil").GetDateTimeOffset() > DateTimeOffset.Now);
			//Kolejne testy polegają na tym, że refresh token jest ważny przez kilka dni:
			Assert.True(refresh.GetProperty("validUntil").GetDateTimeOffset() > DateTimeOffset.Now.AddDays(1));

			Assert.NotEmpty(await session.GetAccessTokenAsync());
		}
	}
}
