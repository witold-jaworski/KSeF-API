# KSeF.Services – wskazówki dla Claude

Lokalny serwis Windows (.NET 9, szablon Worker Service), który udostępnia programom Klienta (VBA, JScript itp.) API KSeF przez potoki nazwane. Jest "wrapperem" oficjalnej biblioteki MF. Opis architektury: `README.md` oraz `KSeF.Services/docs/Opis.md`.

## Biblioteka MF (KSeF.Client)
- To nie jest pakiet NuGet, tylko projekty z sąsiedniego repozytorium `..\ksef-client-csharp` (klon github.com/CIRFMF/ksef-client-csharp), dołączone przez `ProjectReference`.
- Po aktualizacji biblioteki najpierw czytaj `..\ksef-client-csharp\RELEASE_NOTES.md` – zmiany domyślnych wartości (np. format eksportu TAR.GZ od 2.7.0) potrafią zepsuć działający kod bez błędu kompilacji.
- Wzorcowe użycie API: testy E2E w `..\ksef-client-csharp\KSeF.Client.Tests.Core\E2E`.
- Nie modyfikuj plików w `ksef-client-csharp` bez wyraźnej prośby.

## Pakiety NuGet
Wersje pakietów Microsoft w `KSeF.Services.csproj` mają odpowiadać zależnościom KSeF.Client (obecnie 10.0.16), a nie najnowszym wersjom proponowanym przez Visual Studio.

## Struktura kodu
- `KSeF.Services/Api/` – po jednej klasie na żądanie KSeF, dziedziczącej z `HandlerBase`, oznaczonej `[HandlesRequest("Nazwa")]`. Struktury `InputData`/`Results` serializowane do JSON w camelCase.
- `KSeF.Services/Api/Local/` – żądania lokalne (bez wywołań KSeF): certyfikaty, podpis XAdES, kodowanie, QR.
- `KSeF.Services/client/JScript/` – przykłady Klienta, które mają uczyć użytkowników: w `*.wsf` kompletny przebieg z komentarzami (nazwy i argumenty żądań), w `lib/*.js` tylko kod pomocniczy. Pliki `*.js`: UTF-8 bez BOM, polskie litery wyłącznie w komentarzach. Każdy przebieg ma test w `KSeF.Services.Tests/JScriptTests.cs`.
- Dodawanie nowego żądania: `KSeF.Services/docs/Rozbudowa.md`.

## Budowanie i testowanie
- Kompilacja: `dotnet build` w folderze `KSeF.Services`.
- Wywołania KSeF wolno uruchamiać tylko przez projekt `KSeF.Services.Tests` (`dotnet test KSeF.Services.Tests`): wyłącznie środowisko TEST, kontekst NIP 9999999999. Opis: `KSeF.Services.Tests/README.md`.
- Poza tymi testami Claude nie uruchamia wywołań KSeF. Testy na środowisku demo wykonuje użytkownik – podaj mu, co ma sprawdzić.
- Folder `KSeF.Services.Tests/data` (oraz `KSeF.Services/client/JScript/data`) zawiera klucz prywatny i tokeny (ignorowany przez Git) – nie pokazuj ich zawartości.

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
