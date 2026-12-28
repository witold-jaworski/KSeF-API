# Implementacja nowych metod KSeF.Sevices
Dodanie obsługi nowego żądania polega na dodaniu do kodu programu nowej klasy:
1. Dodaj do folderu **\Api** (lub **\Api\Local**) nowy plik klasy, o takiej nazwie jak symbol nowego żądania.
2. Dodaj do klasy atrybut **[HandlesRequest("<symbol żądania>")]**
3. Klasa musi implementować interfejs **IRequestHandler**. Każda z metod tego interfejsu może być wywoływana w ciągu "życia" obiektu tylko raz, i to w takiej kolejności, w jakiej występują w interfejsie.

> [!TIP]
> Można stworzyć klasy, które obsługują kilka różnych żądań. Wtedy umieść nad nimi dodatkowe atrybuty *[HandlesRequest()]*, każdy z symbolem dodatkowego żądania.

> [!IMPORTANT]
> Program jest kompilowany w dwóch wariantach: .NET 9.0 i .NET Framework 4.8. Nowy kod musi się kompilować w obu. Jeżeli w .NET Framework brakuje jakiejś metody, dodaj jej odpowiednik do pliku *Compat.cs* lub folderu *Net48*, a nie wprost do klasy żądania.

Klasę obsługi żądania można stworzyć stworzyć jako rozszerzenie abstrakcyjnej klasy **HandlerBase**. Ta klasa implementuje *IRequestHandler* i inicjalizuje wewnętrzne pola obiektu dostępne dla klasy potomnej:
* **_request**: tekst żądania (przydatny, gdy klasa obsługuje więcej niż jedno).
* **_ksefClient**: serwis *IKSeFClient*, do wywołania żądania. Jest = _null_, gdy pracujesz w trybie _"Local:"_ ("Loca:TEST", "Local:DEMO", itd - por. opis argumentów programu).

Klasa _HandlerBase_ to jednocześnie "biblioteka" wielu użytecznych metod, które obsługują różne drobiazgi powtarzające się w implementacji każdego handlera. \
W szczególności udostępnia właściwości:
* **Scope**: serwis *IServiceProvider* związany z aktywnym zakresem (*scope*) obsługi żądania *_request*. Jego metodą **GetRequiredService\<T\>()** możesz pobierać potrzebne usługi (np. *ICryptographyService*).
* **Logger**: serwis *ILogger*. Używaj go, by odnotować coś w logu programu.
 