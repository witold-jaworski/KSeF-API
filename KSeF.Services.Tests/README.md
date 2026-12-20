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

## Test w różnych sesjach i na różnych kontach Windows
Skrypt *Session0\Test-Sessions.ps1* sprawdza, czy KSeF.Services działa także poza zwykłą sesją użytkownika, np. w zadaniach Harmonogramu z opcją "Run whether user is logged on or not" (sesja 0) lub na koncie SYSTEM. Wykonuje wyłącznie polecenia lokalne, bez połączenia z KSeF. Nie jest częścią `dotnet test`: trzeba go uruchomić samodzielnie. Najpierw skompiluj całe rozwiązanie:
```powershell
dotnet build KSeF-API.sln
```
a potem, w PowerShellu otwartym **jako administrator**, wpisz:
```powershell
.\KSeF.Services.Tests\Session0\Test-Sessions.ps1
```
Skrypt tworzy tymczasowe zadania w Harmonogramie (folder *KSeF.Services.Tests*) i kopię programu w *%ProgramData%*, a na koniec je usuwa. Parametry:
* `-Services <folder>`: folder z programem. Domyślnie najnowsza kompilacja (Debug lub Release).
* `-WithPassword`: dodatkowy wariant z zadaniem, które ma zapisane hasło użytkownika. Windows zapyta o nie w oddzielnym oknie.
* `-CurrentSessionOnly`: sprawdza tylko aktualną sesję. Nie wymaga uprawnień administratora i nie tworzy zadań.

Wyniki i dzienniki programu zapisuje w folderze *data\session0*. Wiersze *OK* i *ZLE* to ocena, a *INFO* to stan faktyczny, np. czy klient z innego konta może otworzyć potoki programu.

Aby sprawdzić w tych warunkach kolejne polecenie, dopisz je do listy `All` w pliku [Checks.cs](../KSeF.Services.SessionClient/Checks.cs). (Klient, którego używa ten skrypt, to oddzielny projekt *KSeF.Services.SessionClient*).

## Dodawanie testów
1. Utwórz klasę z atrybutem `[Collection(KsefCollection.NAME)]` i parametrem konstruktora `KsefSession session` (por. *AuthenticationTests.cs*).
2. Żądania wysyłaj metodą `session.Client.SendAsync("<żądanie>", new { <argumenty> })`. Zwraca rezultat jako `JsonElement`, a błąd zgłasza jako `ServicesException`.
3. Token dostępowy uzyskasz z `session.GetAccessTokenAsync()`. Metoda korzysta z zapisanego refresh tokena, a uwierzytelnia się od nowa tylko wtedy, gdy go nie ma lub wygasł.
