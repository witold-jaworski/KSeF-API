// Operacje na plikach XML faktur
// Wymaga: files.js, dates.js

// Odczytuje plik XML z fakturą w strukturze FA(3). Zwraca obiekt DOMDocument
function loadInvoice(path) {
	var xml = new ActiveXObject("MSXML2.DOMDocument.6.0");
	xml.async = false;             // czekaj na wczytanie całego pliku
	xml.preserveWhiteSpace = true; // zachowaj wcięcia
	if (!xml.load(path)) throw new Error(path + ": " + xml.parseError.reason);
	// Elementy faktury należą do przestrzeni nazw FA(3), więc w ścieżkach XPath trzeba używać jej prefiksu ("fa:"):
	xml.setProperty("SelectionNamespaces", "xmlns:fa='http://crd.gov.pl/wzor/2025/06/25/13775/'");
	return xml;
}

// Zmienia wartość elementu
// Argumenty:
//	xml:	faktura (rezultat loadInvoice)
//	path:	ścieżka XPath elementu, np. "//fa:Fa/fa:P_2"
//	value:	nowa wartość
function setField(xml, path, value) {
	var node = xml.selectSingleNode(path);
	if (node == null) throw new Error("Brak elementu " + path);
	node.text = value;
}

// Tworzy plik XML fikcyjnej faktury, na podstawie wzoru samples\invoice.xml
// Argumenty:
//	path:	ścieżka do pliku, który ma powstać
//	nip:	NIP sprzedawcy
//	number:	numer faktury (musi być niepowtarzalny)
//	date:	data wystawienia (obiekt Date). Fakturę z datą wcześniejszą niż dzisiejsza KSeF uzna za wystawioną offline
function createSampleInvoice(path, nip, number, date) {
	var xml = loadInvoice(fso.BuildPath(scriptFolder(), "samples\\invoice.xml"));
	setField(xml, "//fa:Podmiot1//fa:NIP", nip);
	setField(xml, "//fa:DataWytworzeniaFa", toIsoDate(date));
	setField(xml, "//fa:Fa/fa:P_1", toLocalDate(date));
	setField(xml, "//fa:Fa/fa:P_2", number);
	xml.save(path);
}
