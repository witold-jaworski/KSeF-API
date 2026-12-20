// Zamiana obiektów JScript na tekst JSON i z powrotem.
// (Silnik JScript używany przez cscript.exe nie ma wbudowanego obiektu JSON)

// Zwraca tekst JSON (w jednej linii)
// Argumenty:
//	value:	obiekt, tablica, tekst, liczba, wartość logiczna lub null
function toJson(value) {
	if (value === null || value === undefined) return "null";
	switch (typeof value) {
		case "string": return quoteJson(value);
		case "number": return isFinite(value) ? String(value) : "null";
		case "boolean": return String(value);
	}
	var items = [];
	if (value instanceof Array) {
		for (var i = 0; i < value.length; i++) items.push(toJson(value[i]));
		return "[" + items.join(",") + "]";
	}
	for (var key in value) {
		if (value[key] !== undefined) items.push(quoteJson(key) + ":" + toJson(value[key]));
	}
	return "{" + items.join(",") + "}";
}

// Pomocnicza: ujmuje tekst w cudzysłowy, zamieniając znaki, których nie wolno w nim użyć wprost.
// Znaki końca linii stają się zwykłym tekstem (\r\n), więc cały JSON mieści się w jednej linii.
function quoteJson(text) {
	return '"' + text.replace(/["\\\x00-\x1f\u2028\u2029]/g, function (c) {
		switch (c) {
			case '"': return '\\"';
			case "\\": return "\\\\";
			case "\n": return "\\n";
			case "\r": return "\\r";
			case "\t": return "\\t";
		}
		return "\\u" + ("000" + c.charCodeAt(0).toString(16)).slice(-4);
	}) + '"';
}

// Zwraca tekst dla argumentu "body" żądań ogólnych (tych, których nazwą jest adres API, np. "/api/v2/collective-identifiers").
// To JSON, w którym cudzysłowy są zastąpione apostrofami, a apostrofy z danych - kodem \u0027
// Argumenty:
//	value:	obiekt z danymi
function toBody(value) {
	return toJson(value).replace(/'/g, "\\u0027").replace(/"/g, "'");
}

// Zwraca obiekt odczytany z tekstu JSON
// Argumenty:
//	text:	tekst JSON
function fromJson(text) {
	// Tekst zamieni na obiekt funkcja eval(), która wykonuje każdy podany jej kod. 
	// Dlatego najpierw sprawdzamy, czy to na pewno same dane: po usunięciu wszystkich wartości 
	// mogą w nim pozostać wyłącznie nawiasy, przecinki i dwukropki. 
	var rest = text.replace(/"(?:[^"\\\x00-\x1f]|\\(?:["\\\/bfnrt]|u[0-9a-fA-F]{4}))*"/g, "#")
		.replace(/-?\d+(?:\.\d+)?(?:[eE][+\-]?\d+)?|\btrue\b|\bfalse\b|\bnull\b/g, "#");
	if (!/^[\[\]{},:\s#]+$/.test(rest)) throw new Error("Niepoprawny JSON: " + text.substr(0, 100));
	return eval("(" + text.replace(/\u2028/g, "\\u2028").replace(/\u2029/g, "\\u2029") + ")");
}
