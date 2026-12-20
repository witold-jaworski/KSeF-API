namespace KSeF.Services.Tests.Connector
{
	//Rozpoczęcie przebiegu Connectora: trzy sposoby uzyskania tokena dostępowego (scenariusze S1, S2, S3)
	[Collection(KsefCollection.NAME)]
	public class StartTests
	{
		private static readonly string[] READ_TOKENS = ["#ToBase64", "#DecodeData", "#FromBase64"];
		private static readonly string[] SAVE_TOKENS = ["#ToBase64", "#ToBase64", "#EncodeData"];

		//Kolejne przebiegi, każdy z nowo uruchomionym programem:
		//bez zapisanych tokenów (certyfikat), z ważnym tokenem, i z tokenem do odświeżenia
		[Fact]
		public void GetAccessToken()
		{
			File.Delete(ConnectorSettings.StateFile);
			string first;
			using (var session = new ConnectorSession())
			{
				session.GetCertificate(); //aby ewentualne tworzenie pieczęci nie trafiło do poniższej listy żądań
				session.Requests.Clear();
				first = session.GetAccessToken();
				Assert.Equal(["GetAuthChallenge", "SubmitXadesAuthRequest", "GetAuthStatus", "GetAccessTokens", .. SAVE_TOKENS],
							 session.Requests.Where((r, i) => i == 0 || r != "GetAuthStatus" || session.Requests[i - 1] != r));
				CheckToken(session, first);
				Assert.True(session.Client.Stop());
			}

			using (var session = new ConnectorSession())
			{
				Assert.Equal(first, session.GetAccessToken());
				Assert.Equal(READ_TOKENS, session.Requests);
				CheckToken(session, first);
				session.ExpireAccessToken();
				Assert.True(session.Client.Stop());
			}

			using (var session = new ConnectorSession())
			{
				var token = session.GetAccessToken();
				Assert.NotEqual(first, token);
				Assert.Equal([.. READ_TOKENS, "RefreshAccessToken", .. SAVE_TOKENS], session.Requests);
				CheckToken(session, token);
				Assert.True(session.Client.Stop());
			}
		}

		//Pola tokena, z których korzysta Connector (KSeF.LogNewToken)
		private static void CheckToken(ConnectorSession session, string token)
		{
			var details = session.Invoke("#GetTokenProperties", new() { ["accessToken"] = token });
			Assert.Equal("Nip", details["contextIdType"]!.GetValue<string>());
			Assert.Equal(TestSettings.NIP, details["contextIdValue"]!.GetValue<string>());
			Assert.NotEmpty(details["authMethod"]!.GetValue<string>());
			Assert.Equal("KSeF.Services.Tests", details["subjectDetails"]!["commonName"]!.GetValue<string>());
			Assert.NotNull(details["roles"]);
		}
	}
}
