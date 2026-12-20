// Operacje na plikach i folderach

var fso = new ActiveXObject("Scripting.FileSystemObject");

// Zwraca folder, w którym znajduje się uruchomiony skrypt (*.wsf)
function scriptFolder() {
	return fso.GetParentFolderName(WScript.ScriptFullName);
}

// Zwraca wartość argumentu skryptu (np. /data:"C:\KSeF"), a gdy go nie podano - wartość domyślną
// Argumenty:
//	name:			nazwa argumentu
//	defaultValue:	wartość domyślna
function argument(name, defaultValue) {
	var named = WScript.Arguments.Named;
	return named.Exists(name) ? named.Item(name) : defaultValue;
}

// Tworzy folder, jeżeli jeszcze nie istnieje (razem z brakującymi folderami nadrzędnymi). Zwraca jego ścieżkę
function ensureFolder(path) {
	path = fso.GetAbsolutePathName(path);
	if (!fso.FolderExists(path)) {
		ensureFolder(fso.GetParentFolderName(path));
		fso.CreateFolder(path);
	}
	return path;
}

// Zwraca zawartość pliku tekstowego 
// (Wystarcza dla plików PEM i tokenów, bo składają się wyłącznie ze znaków ASCII)
function readFile(path) {
	var file = fso.OpenTextFile(path, 1); // 1: do odczytu
	var text = file.ReadAll();
	file.Close();
	return text;
}

// Zapisuje tekst do pliku (zastępuje poprzednią zawartość)
function writeFile(path, text) {
	var file = fso.CreateTextFile(path, true);
	file.Write(text);
	file.Close();
}
