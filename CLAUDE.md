# KSeF.Services – wskazówki dla Claude

Lokalny serwis Windows (dwa warianty z tego samego kodu: `net48` i `net9.0`; szablon Worker Service), który udostępnia programom Klienta (VBA, JScript itp.) API KSeF przez potoki nazwane. Jest "wrapperem" oficjalnej biblioteki MF. Opis architektury: `README.md` oraz `KSeF.Services/docs/Opis.md`.

## Biblioteka MF (KSeF.Client)
- To nie jest pakiet NuGet, tylko projekty z sąsiedniego repozytorium `..\ksef-client-csharp` (klon github.com/CIRFMF/ksef-client-csharp), dołączone przez `ProjectReference`.
- Po aktualizacji biblioteki najpierw czytaj `..\ksef-client-csharp\RELEASE_NOTES.md` – zmiany domyślnych wartości (np. format eksportu TAR.GZ od 2.7.0) potrafią zepsuć działający kod bez błędu kompilacji.
- Wzorcowe użycie API: testy E2E w `..\ksef-client-csharp\KSeF.Client.Tests.Core\E2E`.
- Nie modyfikuj plików w `ksef-client-csharp` bez wyraźnej prośby.
- Wariant `net48` używa wersji `netstandard2.0` tej biblioteki, a `net9.0` – wersji `net9.0`.

## Pakiety NuGet
Wersje pakietów Microsoft w `KSeF.Services.csproj` mają odpowiadać zależnościom KSeF.Client (obecnie 10.0.16), a nie najnowszym wersjom proponowanym przez Visual Studio.

## Struktura kodu
- `KSeF.Services/Api/` – po jednej klasie na żądanie KSeF, dziedziczącej z `HandlerBase`, oznaczonej `[HandlesRequest("Nazwa")]`. Struktury `InputData`/`Results` serializowane do JSON w camelCase.
- `KSeF.Services/Api/Local/` – żądania lokalne (bez wywołań KSeF): certyfikaty, podpis XAdES, kodowanie, QR.
- `KSeF.Services/client/JScript/` – przykłady Klienta, które mają uczyć użytkowników: w `*.wsf` kompletny przebieg z komentarzami (nazwy i argumenty żądań), w `lib/*.js` tylko kod pomocniczy. Pliki `*.js`: UTF-8 bez BOM, polskie litery wyłącznie w komentarzach. Każdy przebieg ma test w `KSeF.Services.Tests/JScriptTests.cs`.
- `KSeF.Services/Compat.cs` – operacje, które w obu wariantach wymagają innego kodu (`#if NETFRAMEWORK`). `KSeF.Services/Net48/` – odpowiedniki klas .NET 9, kompilowane tylko w `net48` (PEM, PKCS#8, TAR, HTTP, potoki). Różnice między wariantami umieszczaj tam, a nie w klasach żądań. Wyjątki i komunikaty mają być takie, jak w .NET 9.
- `KSeF.Services/Startup.cs` – początek programu (`Main`): otwiera równolegle biblioteki z listy `KSeF.Services/Preload/<wariant>.txt`, co przyspiesza pierwszy start z udziału sieciowego (wyłącza to parametr `--Preload false`). Nie może używać klas z bibliotek programu. Po zmianie pakietów lub wersji .NET uruchom `PreloadTests`, także dla opublikowanego `net9.0`, i dopisz do listy brakujące nazwy.
- Dodawanie nowego żądania: `KSeF.Services/docs/Rozbudowa.md`.

## Budowanie i testowanie
- Kompilacja: `dotnet build` w folderze `KSeF.Services` (tworzy oba warianty; nowy kod musi się kompilować w obu bez ostrzeżeń).
- Testy sprawdzają jeden wariant naraz: domyślnie `net48`, a drugi po ustawieniu zmiennej `KSEF_SERVICES_FOLDER=net9.0`. Po zmianach w programie uruchom je dla obu.
- Wywołania KSeF wolno uruchamiać tylko przez projekt `KSeF.Services.Tests` (`dotnet test KSeF.Services.Tests`): wyłącznie środowisko TEST, kontekst NIP 9999999999 (wyjątek: `KsefCertificateTests` używa NIP z pliku `data/ksefCertificateNip.txt`, tylko w tym teście; każde uruchomienie zużywa 2 wnioski o certyfikat, a bez tego pliku test jest pomijany). Opis: `KSeF.Services.Tests/README.md`.
- Poza tymi testami Claude nie uruchamia wywołań KSeF. Testy na środowisku demo wykonuje użytkownik – podaj mu, co ma sprawdzić.
- Folder `KSeF.Services.Tests/data` (oraz `KSeF.Services/client/JScript/data`) zawiera klucz prywatny i tokeny (ignorowany przez Git) – nie pokazuj ich zawartości.

## Publikacja na GitHub
- `publishing/Publish-Release.ps1` (uruchamiany przez `publishing/Publish.bat`): kompiluje oba warianty, podpisuje ich pliki `KSeF.Services.exe`, tworzy dwa pliki ZIP (`KSeF.Services-<wersja>-net48.zip` i `-net9.0.zip`), a po potwierdzeniu wysyła `master` (push), znacznik `v<wersja>` i wydanie. Opis wydania pochodzi z "Listy zmian w programie" w `Opis.md` (wpisy od ostatniej wersji, która ma znacznik), więc zachowaj format nagłówka `## wersja 1.2.3.4` i daty w następnej linii.
- `publishing/TestBuild.bat`: to samo z `-DryRun` (niczego nie wysyła), pliki ZIP zostają w `publishing/Builds`. Foldery `Builds` i `Releases` są ignorowane przez Git.
- Publikację i podpis wykonuje użytkownik. Claude może uruchomić tylko `Publish-Release.ps1 -DryRun -NoSign`.

## Dokumentacja i konwencje
- Komentarze w kodzie i dokumentacja – po polsku.
- Każda zmiana żądania (argumenty, rezultat) wymaga aktualizacji jego sekcji w `KSeF.Services/docs/Opis.md` (ARGUMENTY, REZULTAT, przykład JSON).
- Na końcu `Opis.md` jest "Lista zmian w programie" – wpis dla każdej wersji. Numer wersji: `ProductVersion` w `KSeF.Services.csproj`.

## Git
- Repozytorium: github.com/witold-jaworski/KSeF-API, gałąź `master`.
- Commit tylko na prośbę; push wykonuje użytkownik.
- `Uwagi.md`, `ProjectUpdates.txt`, `readme.html` są celowo poza repozytorium – nie dodawaj ich.
- `.editorconfig` wyłącza wybrane ostrzeżenia analizatorów (IDE0079, CA1854, CA1864, CA2208, CA1416) – nowe wyłączenia dodawaj tam, a nie przez `#pragma`.
- Prywatne notatki dla Claude: `CLAUDE.local.md` (ignorowany przez Git).
