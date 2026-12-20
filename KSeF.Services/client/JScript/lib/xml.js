// Operacje na plikach XML faktur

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
