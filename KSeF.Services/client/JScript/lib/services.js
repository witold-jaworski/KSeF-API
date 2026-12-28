// Komunikacja z programem KSeF.Services.exe poprzez potoki nazwane.
// Wymaga: json.js, files.js
//
// Z punktu widzenia skryptu potoki to zwykłe pliki tekstowe o nazwach "\\.\pipe\<prefiks>.out" i "\\.\pipe\<prefiks>.in":
//	*.in	tu skrypt wpisuje żądania,
//	*.out	stąd skrypt odczytuje odpowiedzi.
// Użycie:
//	var ksef = new KsefServices(<folder z KSeF.Services.exe>, "TEST", <folder na dane>);
//	var result = ksef.send("<żądanie>", { <argumenty> });
//	ksef.stop();

// Uruchamia program i otwiera potoki
// Argumenty:
//	folder:		folder, w którym jest KSeF.Services.exe. Gdy pusty: szuka programu skompilowanego w Visual Studio
//	target:		środowisko KSeF: "TEST", "DEMO", "PROD" (wartość parametru --TargetUrl)
//	dataFolder:	folder na dane robocze: w nim powstaną foldery "certs" (klucze publiczne KSeF) i "logs" (dzienniki programu)
function KsefServices(folder, target, dataFolder) {
	var exe = fso.BuildPath(folder || findServicesFolder(), "KSeF.Services.exe");
	if (!fso.FileExists(exe)) throw new Error("Nie znaleziono programu: " + exe);

	// Nazwy potoków muszą być niepowtarzalne, stąd losowy prefiks:
	var prefix = "JScript" + new Date().getTime() + Math.floor(Math.random() * 1000);

	var command = quote(exe)
		+ " --PipesPrefix " + prefix
		+ " --TargetUrl " + target
		+ " --CertsFolder " + quote(ensureFolder(fso.BuildPath(dataFolder, "certs")))
		+ " --LogsFolder " + quote(ensureFolder(fso.BuildPath(dataFolder, "logs")))
		+ " --OutputEncoding windows-1250"; // skrypt nie potrafi odczytać potoku w domyślnym UTF-8

	new ActiveXObject("WScript.Shell").Run(command, 0, false); // 0: ukryte okno, false: nie czekaj na zakończenie

	// Kolejność jest istotna: najpierw *.out, potem *.in
	this.output = openPipe(function () {
		return fso.OpenTextFile("\\\\.\\pipe\\" + prefix + ".out", 1); // 1: do odczytu
	});
	this.input = openPipe(function () {
		return fso.CreateTextFile("\\\\.\\pipe\\" + prefix + ".in", true, true); // ostatnie true: zapis w Unicode
	});
}

// Wysyła żądanie i zwraca jego rezultat (obiekt)
// Argumenty:
//	request:	nazwa żądania, np. "GetAuthStatus"
//	data:		opcjonalny: obiekt z argumentami żądania
// Gdy program zwróci błąd - zgłasza go jako wyjątek
KsefServices.prototype.send = function (request, data) {
	if (data === undefined) {
		this.input.WriteLine(request);
	} else {
		this.input.WriteLine(request + "\t"); // tabulacja na końcu: "w następnej linii są argumenty"
		this.input.WriteLine(toJson(data));
	}
	var text = this.output.ReadLine(); // skrypt czeka tu na odpowiedź

	// Odpowiedź jest zawsze jedną linią. Ewentualne znaki końca linii program zastąpił 
	// znakami o kodach 3 (CR) i 2 (LF) (por. opis parametru --EOLReplacements):
	var result = fromJson(text.replace(/\x03/g, "\r").replace(/\x02/g, "\n"));

	if (result.exception) throw new Error(request + ": " + result.exception.exceptionDescription);
	return result;
};

// Kończy działanie programu. Wywołuj zawsze, także po błędzie - inaczej program pozostanie uruchomiony w tle.
KsefServices.prototype.stop = function () {
	try {
		this.input.WriteLine("END");
		this.input.Close();
		this.output.Close();
	} catch (e) { } // program mógł zakończyć się wcześniej
};

// Pomocnicza: otwiera potok, ponawiając próby do chwili, gdy program będzie gotowy
// Argumenty:
//	open:	funkcja, która otwiera potok i zwraca obiekt TextStream
function openPipe(open) {
	var TIMEOUT = 60; // w sekundach. Pierwsze uruchomienie trwa dłużej, bo program pobiera klucze publiczne KSeF
	for (var i = 0; i < TIMEOUT * 5; i++) {
		try { return open(); }
		catch (e) { WScript.Sleep(200); } // potoku jeszcze nie ma
	}
	throw new Error("KSeF.Services nie odpowiada. Zobacz dziennik programu w folderze \"logs\".");
}

// Pomocnicza: zwraca folder programu skompilowanego w Visual Studio (gdy jest kilka kompilacji - najnowszej)
function findServicesFolder() {
	var bin = fso.BuildPath(scriptFolder(), "..\\..\\bin\\");
	var files = ["Release\\net48\\KSeF.Services.exe", "Debug\\net48\\KSeF.Services.exe",
		"Release\\net9.0\\KSeF.Services.dll", "Debug\\net9.0\\KSeF.Services.dll"]; // w net9.0 data *.exe nie zawsze zmienia się po kompilacji
	var newest = null, newestDate = 0;
	for (var i = 0; i < files.length; i++) {
		var file = bin + files[i];
		if (!fso.FileExists(file)) continue;
		var date = new Date(fso.GetFile(file).DateLastModified).getTime();
		if (date > newestDate) { newest = fso.GetParentFolderName(file); newestDate = date; }
	}
	if (newest == null) throw new Error("Podaj folder z programem KSeF.Services.exe w argumencie /services");
	return fso.GetAbsolutePathName(newest);
}

// Pomocnicza: ujmuje ścieżkę w cudzysłowy (na wypadek spacji)
function quote(path) {
	return '"' + path + '"';
}
