using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace KSeF.Services.Tests.Connector
{
	//Odczyt danych zaszyfrowanych inną wersją programu (scenariusz S11).
	//Connector przechowuje tak tokeny i klucze prywatne, więc nowa wersja musi je odczytać.
	[Collection(KsefCollection.NAME)]
	public class EncryptionTests
	{
		private const string TEXT = "Zażółć gęślą jaźń\r\n\t\"{'token': 'x/y\\z'}\" €";
		private const string PWD = "Tajne hasło: gęślą jaźń";

		//Plik encrypted.json tworzy pierwsza sprawdzana wersja programu i nie jest potem nadpisywany.
		//UWAGA: odczyta go tylko ten sam użytkownik na tym samym komputerze (DAPI)
		[Fact]
		public void DecodeDataOfOtherVersion()
		{
			using var session = new ConnectorSession(offline: true);
			if (!File.Exists(ConnectorSettings.EncryptedFile))
				File.WriteAllText(ConnectorSettings.EncryptedFile, new JsonObject()
				{
					["dapi"] = session.Encrypt(TEXT),
					["aes"] = session.Encrypt(TEXT, PWD)
				}.ToJsonString());
			var stored = JsonNode.Parse(File.ReadAllText(ConnectorSettings.EncryptedFile))!;

			Assert.Equal(TEXT, session.Decrypt(stored["dapi"]!.GetValue<string>()));
			Assert.Equal(TEXT, session.Decrypt(stored["aes"]!.GetValue<string>(), PWD));
			Assert.Equal(TEXT, session.Decrypt(session.Encrypt(TEXT)));
		}

		//Szyfrowanie hasłem, porównane z niezależnym obliczeniem wg algorytmu opisanego w HandlerBase.ToAes256Parameters()
		[Fact]
		public void EncodeWithPassword()
		{
			using var session = new ConnectorSession(offline: true);
			using var aes = Aes.Create();
			var pwd = Encoding.UTF8.GetBytes(PWD);
			aes.Key = SHA256.HashData(pwd);
			Assert.Equal(Convert.ToBase64String(aes.EncryptCbc(Encoding.UTF8.GetBytes(TEXT), pwd[^16..])), session.Encrypt(TEXT, PWD));
		}
	}
}
