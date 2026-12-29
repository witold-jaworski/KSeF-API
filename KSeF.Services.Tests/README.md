# Testy KSeF.Services
Testy uruchamiają skompilowany program *KSeF.Services.exe* i wysyłają do niego żądania przez potoki nazwane, tak samo jak program Klienta. Działają wyłącznie w środowisku KSeF **TEST**, w kontekście NIP **9999999999**. Wymagają połączenia z Internetem.

Uruchomienie (w folderze rozwiązania): `dotnet test KSeF.Services.Tests`, albo okno *Test Explorer* w Visual Studio.

Program ma dwa warianty: *net48* i *net9.0*. Kompilacja testów tworzy oba, a jedno uruchomienie sprawdza jeden z nich: domyślnie *net48*. Drugi wskaż zmienną środowiskową:
```powershell
$env:KSEF_SERVICES_FOLDER = "net9.0"
dotnet test KSeF.Services.Tests
$env:KSEF_SERVICES_FOLDER = $null
```
Po zmianach w programie uruchom testy dla obu wariantów, jeden po drugim (korzystają z tych samych danych roboczych).

## Dane robocze
Testy zapisują je w folderze *KSeF.Services.Tests\data*, który jest ignorowany przez Git (zawiera klucz prywatny i token):
* *seal.pem*: testowa pieczęć firmowa, tworzona poleceniem *#CreateTestSeal*. Jest ważna przez rok, potem testy utworzą nową.
* *refreshToken.json*: refresh token z ostatniego uwierzytelnienia. 
* *certs*: klucze publiczne KSeF.
* *logs*: dzienniki KSeF.Services (przydatne, gdy test się nie powiedzie).
* *certificates*, *packages*: pliki tworzone przez *CertificateTests.cs* i *FakeServerTests.cs* (fikcyjne certyfikaty i faktury).
* *jscript*: to samo dla testów przykładowych skryptów (por. niżej).
* *ksefCertificateNip.txt*, *ksef-certificates*: numer NIP i pliki testu *KsefCertificateTests.cs* (por. niżej).

Każdy z tych plików można usunąć: zostanie odtworzony przy następnym uruchomieniu testów (oprócz *ksefCertificateNip.txt*, który tworzysz samodzielnie).

## Przykładowe skrypty JScript
*JScriptTests.cs* uruchamia skrypty z folderu [client/JScript](../KSeF.Services/client/JScript/README.md) programem *cscript.exe* i sprawdza, czy zakończyły się sukcesem (kodem 0). Dzięki temu przykłady dla użytkowników są zawsze zgodne z programem.

## Testy wzorowane na programie Connector
Klasy z folderu *Connector* uruchamiają KSeF.Services i rozmawiają z nim dokładnie tak, jak Connector (VBA): z tymi samymi parametrami programu, żądaniami w UTF-16, odpowiedziami w windows-1250, i z tą samą kolejnością żądań. (Pozostałe testy używają w potokach UTF-8).

| Plik | Co sprawdza |
|---|---|
| *StartTests.cs* | uzyskanie tokena: certyfikatem, z zapisanego stanu, przez odświeżenie |
| *ReceiveTests.cs* | pobieranie faktur paczkami i "jedna po drugiej" |
| *SendTests.cs* | sesja interaktywna i wsadowa, faktury offline, korekta techniczna, duplikat, UPO, identyfikatory zbiorcze płatności |
| *OfflineTests.cs* | linki dla kodów QR w trybie `Local:TEST` |
| *EncryptionTests.cs* | szyfrowanie oraz odczyt danych zaszyfrowanych inną wersją programu |
| *ErrorTests.cs* | błędy, które wystąpiły w dziennikach Connectora |

>[!NOTE]
>*SendTests.cs* przy każdym uruchomieniu wysyła do KSeF TEST kilka nowych, fikcyjnych faktur. Ich wzorem są faktury zakupu pobrane z KSeF TEST, w których test zamienia miejscami sprzedawcę i nabywcę.

Dane robocze tych testów są w folderze *data\connector*. Pliki z podfolderu *source* to wzory faktur, a *Wyniki testów* zawiera pliki z ostatniego uruchomienia.

### Porównanie wersji programu
Te same testy można wykonać na innej, np. opublikowanej wersji programu. Wpisz jej folder (zamiast nazwy wariantu) w zmienną środowiskową:
```powershell
$env:KSEF_SERVICES_FOLDER = "C:\Programy\KSeF.Services"
dotnet test KSeF.Services.Tests --filter "FullyQualifiedName~Tests.Connector"
$env:KSEF_SERVICES_FOLDER = $null
```
* Podfolder *responses* zawiera dla każdej wersji plik z budową odpowiedzi: nazwami pól, typami i formatami dat (bez danych). Porównaj dwa takie pliki, aby znaleźć różnice, których nie wykryły testy. Porównuj pliki z pełnych przebiegów: każde uruchomienie zastępuje plik swojej wersji.
* Plik *encrypted.json* tworzy pierwsza sprawdzana wersja, a kolejne muszą go odczytać. Odczyta go tylko to samo konto Windows na tym samym komputerze.

## Certyfikaty i klucze prywatne
*CertificateTests.cs* sprawdza odczyt i zapis certyfikatów: PEM (klucze PKCS#8, PKCS#1 i SEC1), PFX i P12, z hasłem i bez, z kluczami RSA i ECDSA, a także podpis XAdES i błędy (np. złe hasło, klucz od innego certyfikatu). Wzorcem jest .NET 9, w którym działają testy. Wariant *net48* ma do tych operacji własny kod (folder *KSeF.Services\Net48*). Testy działają w trybie `Local:TEST`.

## Wydawanie certyfikatów KSeF
*KsefCertificateTests.cs* wykonuje w środowisku TEST pełny proces, osobno dla klucza RSA i ECDSA: *CreateKsefCsr*, wysłanie wniosku, *CompleteKSeFCertificate*, uwierzytelnienie nowym certyfikatem i jego unieważnienie.

Każde uruchomienie składa dwa wnioski, a ich liczba dla jednego podmiotu jest ograniczona. Dlatego ten test (jako jedyny) działa w kontekście innego NIP. Wpisz ten numer (najlepiej fikcyjny, z poprawną cyfrą kontrolną) do pliku *data\ksefCertificateNip.txt*. Gdy nie ma tego pliku, test jest pomijany.

## Żądania sprawdzane na lokalnym serwerze
*FakeServerTests.cs* nie łączy się z KSeF: odpowiedzi przygotowuje sam test. Sprawdza to, czego nie da się wymusić w środowisku TEST: paczki faktur w różnych odmianach formatów ZIP i TAR.GZ, połączenie wydanego certyfikatu KSeF z kluczem prywatnym (*CompleteKSeFCertificate*) i treść żądań ogólnych.

## Dziennik żądań HTTP
*HttpLogTests.cs* nie łączy się z KSeF. Uruchamia program z adresem lokalnego serwera, który udaje KSeF: odpowiada powoli i w porcjach, tak jak prawdziwy serwer. Sprawdza, czy przy dzienniku na poziomie *Trace* odpowiedź dociera do programu nienaruszona, a długa treść nie trafia do dziennika. Wymaga kluczy publicznych KSeF w folderze *data\certs*, więc uruchom najpierw dowolny inny test. Dziennik programu zapisuje w podfolderze *data\logs\http-trace*.

## Biblioteki otwierane przy starcie
*PreloadTests.cs* sprawdza, czy na liście *KSeF.Services\Preload\\<wariant\>.txt* są wszystkie biblioteki z folderu programu, które wczytuje on podczas startu (w trybie `Local:TEST` i `TEST`). Program otwiera je równolegle na samym początku (por. *Startup.cs*), aby szybciej uruchamiać się z udziału sieciowego. Gdy test się nie powiedzie, dopisz do listy nazwy, które wymienia. Drugi test sprawdza wyłączanie tego mechanizmu parametrem *--Preload*.

Kompilacja *net9.0* korzysta ze środowiska .NET zainstalowanego na komputerze, więc test nie sprawdza jego bibliotek. Po zmianie wersji .NET lub pakietów wykonaj go także dla opublikowanego programu:
```powershell
$env:KSEF_SERVICES_FOLDER = "$PWD\KSeF.Services\bin\Release\net9.0\publish\win-x64"
dotnet test KSeF.Services.Tests --filter "FullyQualifiedName~PreloadTests"
$env:KSEF_SERVICES_FOLDER = $null
```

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
* `-Services <folder>`: folder z programem. Domyślnie najnowsza kompilacja (Debug lub Release, *net48* lub *net9.0*).
* `-WithPassword`: dodatkowy wariant z zadaniem, które ma zapisane hasło użytkownika. Windows zapyta o nie w oddzielnym oknie.
* `-CurrentSessionOnly`: sprawdza tylko aktualną sesję. Nie wymaga uprawnień administratora i nie tworzy zadań.

Wyniki i dzienniki programu zapisuje w folderze *data\session0*. Wiersze *OK* i *ZLE* to ocena, a *INFO* to stan faktyczny, np. czy klient z innego konta może otworzyć potoki programu.

Aby sprawdzić w tych warunkach kolejne polecenie, dopisz je do listy `All` w pliku [Checks.cs](../KSeF.Services.SessionClient/Checks.cs). (Klient, którego używa ten skrypt, to oddzielny projekt *KSeF.Services.SessionClient*).

## Dodawanie testów
1. Utwórz klasę z atrybutem `[Collection(KsefCollection.NAME)]` i parametrem konstruktora `KsefSession session` (por. *AuthenticationTests.cs*).
2. Żądania wysyłaj metodą `session.Client.SendAsync("<żądanie>", new { <argumenty> })`. Zwraca rezultat jako `JsonElement`, a błąd zgłasza jako `ServicesException`.
3. Token dostępowy uzyskasz z `session.GetAccessTokenAsync()`. Metoda korzysta z zapisanego refresh tokena, a uwierzytelnia się od nowa tylko wtedy, gdy go nie ma lub wygasł.
