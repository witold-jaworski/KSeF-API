# Testy KSeF.Services
Testy uruchamiają skompilowany program *KSeF.Services.exe* i wysyłają do niego żądania przez potoki nazwane, tak samo jak program Klienta. Działają wyłącznie w środowisku KSeF **TEST**, w kontekście NIP **9999999999**. Wymagają połączenia z Internetem.

Uruchomienie (w folderze rozwiązania): `dotnet test KSeF.Services.Tests`, albo okno *Test Explorer* w Visual Studio.

## Dane robocze
Testy zapisują je w folderze *KSeF.Services.Tests\data*, który jest ignorowany przez Git (zawiera klucz prywatny i token):
* *seal.pem*: testowa pieczęć firmowa, tworzona poleceniem *#CreateTestSeal*. Jest ważna przez rok, potem testy utworzą nową.
* *refreshToken.json*: refresh token z ostatniego uwierzytelnienia. 
* *certs*: klucze publiczne KSeF.
* *logs*: dzienniki KSeF.Services (przydatne, gdy test się nie powiedzie).
* *jscript*: to samo dla testów przykładowych skryptów (por. niżej).

Każdy z tych plików można usunąć: zostanie odtworzony przy następnym uruchomieniu testów.

## Przykładowe skrypty JScript
*JScriptTests.cs* uruchamia skrypty z folderu [client/JScript](../KSeF.Services/client/JScript/README.md) programem *cscript.exe* i sprawdza, czy zakończyły się sukcesem (kodem 0). Dzięki temu przykłady dla użytkowników są zawsze zgodne z programem.

## Dodawanie testów
1. Utwórz klasę z atrybutem `[Collection(KsefCollection.NAME)]` i parametrem konstruktora `KsefSession session` (por. *AuthenticationTests.cs*).
2. Żądania wysyłaj metodą `session.Client.SendAsync("<żądanie>", new { <argumenty> })`. Zwraca rezultat jako `JsonElement`, a błąd zgłasza jako `ServicesException`.
3. Token dostępowy uzyskasz z `session.GetAccessTokenAsync()`. Metoda korzysta z zapisanego refresh tokena, a uwierzytelnia się od nowa tylko wtedy, gdy go nie ma lub wygasł.
