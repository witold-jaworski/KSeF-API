<#
.SYNOPSIS
	Kompiluje wersję Release programu KSeF.Services, pakuje ją do pliku ZIP, wysyła zmiany na GitHub (push) i publikuje tam wydanie (Release).

.DESCRIPTION
	Kroki:
	1. Kontrola: gałąź master, brak niezatwierdzonych zmian i nowych plików w KSeF.Services, brak na origin/master zmian, których nie ma lokalnie,
	   brak znacznika (tag) dla tej wersji, dostępny i zalogowany GitHub CLI (gh).
	2. Numer wersji (ProductVersion) z KSeF.Services.csproj, opis zmian z "Listy zmian w programie" (docs/Opis.md):
	   wpisy wszystkich wersji nowszych od ostatniej opublikowanej.
	3. Kompilacja (dotnet publish: self-contained, win-x64) do tego samego folderu, którego używa polecenie Publish w Visual Studio.
	   Folder jest usuwany przed kompilacją (aby nie zabrać starych plików).
	4. Podpis cyfrowy pliku KSeF.Services.exe skryptem $SignScript (z jednym argumentem: ścieżką pliku) i kontrola podpisu.
	5. Plik publishing/Builds/KSeF.Services-<wersja>.zip (istniejący plik jest zastępowany). Jego zawartość:
			Program\		skompilowany program
			client\			przykłady Klienta (tylko pliki, które są w repozytorium: bez kluczy i tokenów z client\JScript\data)
			docs\Opis.md	opis programu
			LICENSE.txt
	6. Po potwierdzeniu: wysłanie na GitHub zatwierdzonych zmian (push gałęzi master), przeniesienie pliku ZIP do publishing/Releases,
	   znacznik v<wersja> (wysłany do origin) i wydanie na GitHub z plikiem ZIP.
	W folderze Releases zostają tylko opublikowane pliki ZIP, jako archiwum. Folder Builds zawiera pliki ZIP z -DryRun
	(TestBuild.bat), a także opis wydania (notes.md), gdy nie powiodło się jego utworzenie. Oba foldery są pomijane przez Git (.gitignore).
	Skrypt leży w podfolderze publishing repozytorium i może być uruchamiany z dowolnego folderu.

.PARAMETER DryRun
	Tylko kroki 1-5 (bez kontroli gh). Niczego nie wysyła na GitHub. Pozwala sprawdzić wynik przed publikacją.
	Niespełnione warunki z kroku 1 (i brak skryptu podpisu) są wtedy tylko ostrzeżeniami. Plik ZIP pozostaje w folderze Builds.

.PARAMETER NoSign
	Pomiń podpis KSeF.Services.exe (krok 4). Dozwolone tylko razem z -DryRun.

.PARAMETER Yes
	Nie pytaj o potwierdzenie przed wysłaniem zmian, utworzeniem znacznika i wydania.

.EXAMPLE
	.\Publish-Release.ps1 -DryRun
	.\Publish-Release.ps1 -DryRun -NoSign
	.\Publish-Release.ps1
#>
[CmdletBinding()]
param(
	[switch]$DryRun,
	[switch]$NoSign,
	[switch]$Yes
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8 #git zwraca teksty (np. opisy zmian) w UTF-8
#Skrypt podpisu pliku *.exe (argument: ścieżka pliku). Dysk U: jest utworzony poleceniem subst.
$SignScript = 'U:\Documents\ZigZak\Inne\Code Signing\DigiCert\sign.bat'
$RepoUrl = 'https://github.com/witold-jaworski/KSeF-API' #do linków w opisie wydania
$repoRoot = Split-Path -Parent $PSScriptRoot
$libraryDir = Join-Path (Split-Path -Parent $repoRoot) 'ksef-client-csharp' #biblioteka MF
$buildDir = Join-Path $repoRoot 'KSeF.Services\bin\Release\net9.0\publish\win-x64' #ten sam folder, co w FolderProfile.pubxml
$outDir = Join-Path $PSScriptRoot 'Releases'
$workDir = Join-Path $PSScriptRoot 'Builds'
$notesFile = Join-Path $workDir 'notes.md'
Set-Location -LiteralPath $repoRoot

#Usuwa opis wydania (notes.md) z folderu Builds
function Remove-NotesFile {
	if (Test-Path -LiteralPath $notesFile) { Remove-Item -LiteralPath $notesFile -Force }
}

#Przerywa skrypt z komunikatem błędu
#Argumenty:
#	message: opis błędu
function Stop-Release([string]$message) {
	Write-Host "BŁĄD: $message" -ForegroundColor Red
	exit 1
}

#Zgłasza niespełniony warunek publikacji: w trybie -DryRun jako ostrzeżenie, w przeciwnym razie jako błąd (Stop-Release)
#Argumenty:
#	message: opis niespełnionego warunku
function Stop-OrWarn([string]$message) {
	if ($DryRun) { Write-Host "UWAGA: $message" -ForegroundColor Yellow }
	else { Stop-Release $message }
}

#Wypisuje nagłówek kolejnego kroku
#Argumenty:
#	text: nazwa kroku
function Write-Step([string]$text) {
	Write-Host ""
	Write-Host "== $text" -ForegroundColor Cyan
}

#Uruchamia git i zwraca jego wynik; przerywa skrypt, gdy git zgłosi błąd
#Argumenty:
#	gitArgs: argumenty polecenia git
function Invoke-Git([string[]]$gitArgs) {
	$out = & git @gitArgs
	if ($LASTEXITCODE -ne 0) { Stop-Release "polecenie 'git $($gitArgs -join ' ')' zakończyło się błędem." }
	return $out
}

#Zwraca znacznik (tag) wersji: "v" i numer bez czwartej liczby, gdy jest równa 0 (np. 1.0.1.0 -> v1.0.1)
#Argumenty:
#	number: pełny numer wersji (cztery liczby)
function Get-Tag([string]$number) {
	return 'v' + ($number -replace '^(\d+\.\d+\.\d+)\.0$', '$1')
}

#Zwraca pełny numer wersji (ProductVersion) z pliku projektu
function Get-Version {
	$text = Get-Content -LiteralPath 'KSeF.Services\KSeF.Services.csproj' -Raw -Encoding UTF8
	$m = [regex]::Match($text, '<ProductVersion>(\d+\.\d+\.\d+\.\d+)</ProductVersion>')
	if (-not $m.Success) { Stop-Release 'nie znaleziono ProductVersion (czterech liczb) w KSeF.Services.csproj.' }
	return $m.Groups[1].Value
}

#Zwraca opis wydania z "Listy zmian w programie" (docs/Opis.md): wpis tej wersji, a po nim wpisy poprzednich, 
#aż do ostatniej opublikowanej (czyli takiej, która ma znacznik). Względne linki zamienia na pełne adresy GitHub.
#Argumenty:
#	number:	pełny numer publikowanej wersji
#	tags:	istniejące znaczniki
function Get-ReleaseNotes([string]$number, [string[]]$tags) {
	$text = [IO.File]::ReadAllText((Join-Path $repoRoot 'KSeF.Services\docs\Opis.md'), [Text.Encoding]::UTF8) -replace "`r", ''
	#Wpis: nagłówek "## wersja <numer>", w następnej linii data (rrrr-mm-dd), potem opis - do następnego nagłówka
	$entries = [regex]::Matches($text, '(?ms)^## wersja (\d+\.\d+\.\d+\.\d+)[ \t]*\n(?:(\d{4}-\d{2}-\d{2})[ \t]*\n)?(.*?)(?=^#{1,2} |\z)')
	$notes = New-Object System.Collections.Generic.List[string]
	$found = $false
	foreach ($entry in $entries) {
		$entryNumber = $entry.Groups[1].Value
		$body = $entry.Groups[3].Value.Trim()
		if ($entryNumber -eq $number) {
			if ($body -eq '') { Stop-Release "wpis 'wersja $number' w docs\Opis.md jest pusty." }
			$found = $true
			$notes.Add($body)
		}
		elseif ($found) {
			if ($tags -contains (Get-Tag $entryNumber)) { break }
			$notes.Add("## wersja $entryNumber`n$body")
		}
	}
	if (-not $found) { Stop-Release "w docs\Opis.md nie ma wpisu '## wersja $number'." }
	$base = "$RepoUrl/blob/$(Get-Tag $number)/KSeF.Services"
	return ($notes -join "`n`n").Replace('](#', "]($base/docs/Opis.md#").Replace('](../', "]($base/")
}

#--- 1. Kontrola stanu repozytorium ---
if ($NoSign -and -not $DryRun) { Stop-Release 'opcja -NoSign jest dozwolona tylko razem z -DryRun.' }
Write-Step 'Kontrola repozytorium'
$branch = (Invoke-Git @('rev-parse', '--abbrev-ref', 'HEAD')).Trim()
if ($branch -ne 'master') { Stop-OrWarn "bieżąca gałąź to '$branch', a powinna być 'master'." }

$dirty = @(Invoke-Git @('status', '--porcelain', '--untracked-files=no')) | Where-Object { $_ }
if ($dirty) { Stop-OrWarn ("niezatwierdzone zmiany:`n" + ($dirty -join "`n")) }
#Nowe pliki w folderze projektu mogą trafić do kompilacji, choć nie ma ich w repozytorium
$untracked = @(Invoke-Git @('ls-files', '--others', '--exclude-standard', '--', 'KSeF.Services')) | Where-Object { $_ }
if ($untracked) { Stop-OrWarn ("nowe pliki, których nie ma w repozytorium:`n" + ($untracked -join "`n")) }

Invoke-Git @('fetch', '--quiet', 'origin') | Out-Null
$head = (Invoke-Git @('rev-parse', 'HEAD')).Trim()
if ([int](Invoke-Git @('rev-list', '--count', 'HEAD..origin/master')) -gt 0) { Stop-OrWarn 'na origin/master są zmiany, których nie ma lokalnie (najpierw je pobierz).' }
$toPush = @(Invoke-Git @('log', '--format=%h %ad %s', '--date=short', 'origin/master..HEAD')) | Where-Object { $_ }
$toPush = @($toPush)

$number = Get-Version
$tag = Get-Tag $number
$version = $tag.Substring(1)
$tags = @(Invoke-Git @('tag', '--list')) + @(Invoke-Git @('ls-remote', '--tags', 'origin') | ForEach-Object { ($_ -split 'refs/tags/')[1] -replace '\^\{\}$', '' })
$notes = Get-ReleaseNotes $number $tags
Write-Host "Wersja: $number (znacznik $tag, commit $($head.Substring(0, 7)))"
Write-Host "Zmiany do wysłania (push): $($toPush.Count)"
if ($tags -contains $tag) { Stop-OrWarn "znacznik $tag już istnieje (lokalnie lub na GitHub). Czy zmieniłeś ProductVersion?" }

if (-not (Test-Path -LiteralPath $libraryDir)) { Stop-Release "brak folderu biblioteki MF: $libraryDir." }
Write-Host "Biblioteka MF: $(Invoke-Git @('-C', $libraryDir, 'log', '-1', '--format=%s (commit %h, %ad)', '--date=short'))"
$libraryChanges = @(Invoke-Git @('-C', $libraryDir, 'status', '--porcelain', '--untracked-files=no')) | Where-Object { $_ }
if ($libraryChanges) { Write-Host ("Lokalne zmiany w bibliotece MF:`n" + ($libraryChanges -join "`n")) }

if (-not $DryRun) {
	if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { Stop-Release 'brak GitHub CLI (gh). Instalacja: winget install GitHub.cli' }
	& cmd.exe /c 'gh auth status >nul 2>&1'
	if ($LASTEXITCODE -ne 0) { Stop-Release 'GitHub CLI nie jest zalogowany. Uruchom: gh auth login' }
}

$doSign = -not $NoSign
if ($doSign -and -not (Test-Path -LiteralPath $SignScript)) {
	Stop-OrWarn "nie znaleziono skryptu podpisu $SignScript (czy istnieje dysk U:?). KSeF.Services.exe nie zostanie podpisany."
	$doSign = $false
}

#--- 2. Kompilacja ---
Write-Step 'Kompilacja Release'
$running = @(Get-Process -Name 'KSeF.Services' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($buildDir, [StringComparison]::OrdinalIgnoreCase) })
if ($running) { Stop-Release "program z folderu $buildDir jest uruchomiony (proces $($running.Id -join ', ')). Zakończ go i spróbuj ponownie." }
New-Item -ItemType Directory -Path $workDir -Force | Out-Null
Remove-NotesFile
#Folder jest usuwany w całości, aby do pakietu nie trafiły pliki z wcześniejszych kompilacji
if (Test-Path -LiteralPath $buildDir) { Remove-Item -LiteralPath $buildDir -Recurse -Force }

#Te same ustawienia, co w FolderProfile.pubxml (tego pliku nie ma w repozytorium). Ostrzeżenia biblioteki MF są pomijane.
& dotnet publish 'KSeF.Services\KSeF.Services.csproj' -c Release -r win-x64 --self-contained true -o $buildDir -nologo -v quiet -clp:ErrorsOnly
if ($LASTEXITCODE -ne 0) { Stop-Release 'kompilacja nie powiodła się.' }

$exe = Join-Path $buildDir 'KSeF.Services.exe'
if (-not (Test-Path -LiteralPath $exe)) { Stop-Release "brak pliku $exe po kompilacji." }
$info = (Get-Item -LiteralPath $exe).VersionInfo
if ($info.ProductVersion -ne "$number+$head") { Stop-Release "KSeF.Services.exe ma wersję $($info.ProductVersion), a oczekiwano $number+$head." }
$runtime = (Get-Content -LiteralPath (Join-Path $buildDir 'KSeF.Services.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks[0].version
Write-Host "KSeF.Services.exe: $($info.ProductVersion), środowisko .NET $runtime"

#--- 3. Podpis cyfrowy ---
if ($doSign) {
	Write-Step 'Podpis KSeF.Services.exe'
	& $SignScript $exe
	if ($LASTEXITCODE -ne 0) { Stop-Release "podpis nie powiódł się (skrypt $SignScript zwrócił kod $LASTEXITCODE)." }
	$signature = Get-AuthenticodeSignature -LiteralPath $exe
	if ($signature.Status -ne 'Valid') { Stop-Release "KSeF.Services.exe nie ma poprawnego podpisu (stan: $($signature.Status), $($signature.StatusMessage))." }
	if (-not $signature.TimeStamperCertificate) { Stop-Release 'podpis KSeF.Services.exe nie ma znacznika czasu.' }
	Write-Host ("Podpis poprawny: {0}, znacznik czasu: {1}" -f `
		$signature.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false), `
		$signature.TimeStamperCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)) -ForegroundColor Green
}
else {
	Write-Host ""
	Write-Host 'UWAGA: KSeF.Services.exe nie jest podpisany.' -ForegroundColor Yellow
}

#--- 4. Plik ZIP ---
Write-Step 'Pakowanie'
#Zawartość pakietu: ścieżka w pliku ZIP -> plik na dysku
$files = [ordered]@{}
Get-ChildItem -LiteralPath $buildDir -Recurse -File | ForEach-Object {
	$files['Program/' + $_.FullName.Substring($buildDir.Length + 1).Replace('\', '/')] = $_.FullName
}
#Tylko pliki z repozytorium: w client\JScript\data mogą być klucze prywatne i tokeny
foreach ($path in Invoke-Git @('-c', 'core.quotepath=off', 'ls-files', '--', 'KSeF.Services/client', 'KSeF.Services/docs/Opis.md')) {
	$files[$path.Substring('KSeF.Services/'.Length)] = Join-Path $repoRoot $path
}
$files['LICENSE.txt'] = Join-Path $repoRoot 'LICENSE.txt'

#Plik ZIP powstaje w folderze Builds; do archiwum w Releases trafia dopiero przy publikacji
$zip = Join-Path $workDir "KSeF.Services-$version.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
	foreach ($name in $files.Keys) {
		[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $files[$name], $name, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
	}
}
finally { $archive.Dispose() }
#Plików programu jest kilkaset, więc wypisujemy tylko ich liczbę
$files.Keys | Where-Object { $_ -notlike 'Program/*' } | ForEach-Object { Write-Host "  $_" }
Write-Host "  Program/ (plików: $(@($files.Keys | Where-Object { $_ -like 'Program/*' }).Count))"
Write-Host ("Utworzony plik: {0} ({1:N1} MB)" -f $zip, ((Get-Item -LiteralPath $zip).Length / 1MB))

Write-Host ""
Write-Host "Opis wydania:" -ForegroundColor Cyan
Write-Host $notes
if ($toPush.Count -gt 0) {
	Write-Host ""
	Write-Host "Zmiany do wysłania na GitHub (push):" -ForegroundColor Cyan
	$toPush | ForEach-Object { Write-Host "  $_" }
}

if ($DryRun) {
	Write-Host ""
	Write-Host "Tryb -DryRun: niczego nie wysłano na GitHub. Plik ZIP pozostaje w folderze $workDir." -ForegroundColor Yellow
	exit 0
}

#--- 5. Wysłanie zmian, znacznik i wydanie na GitHub ---
if (-not $Yes) {
	Write-Host ""
	$answer = Read-Host "Wysłać zmiany ($($toPush.Count)) i znacznik $tag oraz opublikować wydanie na GitHub? (t/n)"
	if ($answer -notmatch '^[tTyY]') { Write-Host "Przerwane. Nic nie zostało wysłane ani opublikowane. Plik ZIP pozostaje w folderze $workDir."; exit 0 }
}

if ($toPush.Count -gt 0) {
	Write-Step 'Wysłanie zmian (push)'
	Invoke-Git @('push', 'origin', "${head}:refs/heads/master") | Out-Null
}

#Przeniesienie pliku ZIP do Releases (przed znacznikiem, aby błąd nie przerwał publikacji w połowie)
Write-Step 'Przeniesienie pliku ZIP do Releases'
New-Item -ItemType Directory -Path $outDir -Force | Out-Null
$releaseZip = Join-Path $outDir (Split-Path -Leaf $zip)
Move-Item -LiteralPath $zip -Destination $releaseZip -Force
$zip = $releaseZip
Write-Host "Plik: $zip"

Write-Step "Znacznik $tag"
Invoke-Git @('tag', '-a', $tag, '-m', "Wersja $number", $head) | Out-Null
Invoke-Git @('push', 'origin', $tag) | Out-Null

Write-Step 'Wydanie na GitHub'
[IO.File]::WriteAllText($notesFile, $notes, (New-Object Text.UTF8Encoding $false))
& gh release create $tag $zip --verify-tag --title "KSeF.Services $version" --notes-file $notesFile
if ($LASTEXITCODE -ne 0) {
	Stop-Release "utworzenie wydania nie powiodło się. Zmiany i znacznik $tag są już na GitHub; po usunięciu przyczyny uruchom: gh release create $tag `"$zip`" --verify-tag --title `"KSeF.Services $version`" --notes-file `"$notesFile`""
}
Remove-NotesFile
Write-Host ""
Write-Host "Gotowe: wydanie $tag opublikowane." -ForegroundColor Green
