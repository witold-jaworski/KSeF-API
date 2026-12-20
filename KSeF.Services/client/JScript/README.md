# Przykłady w JScript
Te skrypty pokazują, jak korzystać z KSeF.Services w języku, który nie ma ani biblioteki kryptograficznej, ani obsługi JSON. Wystarczy do nich sam Windows: uruchamia je program *cscript.exe*. Działają w środowisku **TEST** KSeF, domyślnie w kontekście NIP 9999999999.

## Od czego zacząć
1. [Pobierz](https://github.com/witold-jaworski/KSeF-API/releases) program KSeF.Services albo skompiluj go w Visual Studio.
2. Otwórz linię poleceń w folderze z tymi skryptami i uruchom je w tej kolejności:
```
cscript auth-certificate.wsf /services:"C:\folder z programem"
cscript auth-refresh-token.wsf /services:"C:\folder z programem"
cscript list-invoices.wsf /services:"C:\folder z programem"
```
Jeżeli program skompilowałeś samodzielnie, możesz pominąć argument */services*: skrypt użyje najnowszej kompilacji (Debug lub Release). Opis wszystkich argumentów wyświetla np. `cscript auth-certificate.wsf /?`.

>[!NOTE]
>Nie uruchamiaj plików *\*.wsf* dwukrotnym kliknięciem myszki. Windows użyje wtedy programu *wscript.exe*, który wyświetla każdy komunikat skryptu w osobnym oknie dialogowym. Można je wszystkie przeklikać, ale po co?

## Przebiegi (*.wsf)
Każdy plik to jeden kompletny przebieg. Czytaj go od góry do dołu: kolejne kroki są opisane w komentarzach.

| Plik | Co robi | Żądania |
|---|---|---|
| *auth-certificate.wsf* | uwierzytelnia się certyfikatem i zapisuje refresh token | *#CreateTestSeal*, *GetAuthChallenge*, *SubmitXadesAuthRequest*, *GetAuthStatus*, *GetAccessTokens* |
| *auth-refresh-token.wsf* | uzyskuje nowy token dostępowy za pomocą zapisanego refresh tokena | *RefreshAccessToken* |
| *list-invoices.wsf* | wyświetla listę faktur z ostatnich dni, pobieraną strona po stronie | *RefreshAccessToken*, *ListSubjectInvoices* |

Wszystkie żądania opisuje [Opis.md](../../docs/Opis.md).

## Pliki pomocnicze (lib\\*.js)
Przebiegi dołączają je elementami `<script src="...">`. Możesz ich użyć we własnych skryptach.
* *json.js*: zamiana obiektów na tekst JSON (`toJson`) i z powrotem (`fromJson`).
* *files.js*: pliki, foldery i argumenty skryptu.
* *dates.js*: daty w formacie wymaganym przez KSeF.
* *services.js*: uruchomienie KSeF.Services, otwarcie potoków i wysyłanie żądań (`KsefServices`). Od tego pliku zacznij, jeżeli chcesz napisać klienta w innym języku.

## Dane robocze
Skrypty zapisują je w podfolderze *data* (inny możesz wskazać argumentem */data*): certyfikat z kluczem prywatnym (*seal.pem*), refresh token (*refreshToken.txt*), klucze publiczne KSeF (*certs*) i dzienniki programu (*logs*).

>[!IMPORTANT]
>W tych przykładach klucz prywatny i refresh token są zapisane otwartym tekstem, bo dotyczą tylko środowiska TEST. We własnym programie przechowuj je zaszyfrowane, np. za pomocą żądania *#EncodeData*.

## Uwagi dla autorów skryptów
* Pliki *\*.js* zapisuj w UTF-8 **bez** BOM, a polskich liter używaj w nich tylko w komentarzach: *cscript.exe* odczytuje te pliki w stronie kodowej Windows (ANSI). W plikach *\*.wsf* polskie litery są bezpieczne, bo kodowanie jest podane w ich pierwszej linii.
* Skrypt odczytuje odpowiedzi programu w kodowaniu windows-1250 (*--OutputEncoding*), więc znaki spoza tej strony kodowej zostaną zniekształcone. 
