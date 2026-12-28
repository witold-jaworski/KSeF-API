<#
.SYNOPSIS
Sprawdza, czy KSeF.Services działa w różnych sesjach i na różnych kontach Windows.

.DESCRIPTION
Tworzy tymczasowe zadania w Harmonogramie zadań, uruchamia w nich KSeF.Services razem z Klientem (projekt KSeF.Services.SessionClient),
wyświetla wyniki, a na koniec usuwa te zadania i pliki robocze. Wykonuje wyłącznie polecenia lokalne: nie łączy się z KSeF.
Wymaga uruchomienia jako administrator (oprócz wariantu -CurrentSessionOnly).

.PARAMETER Services
Folder z programem KSeF.Services.exe. Domyślnie: najnowsza kompilacja (Debug lub Release).

.PARAMETER WithPassword
Dodaje wariant z zadaniem, które ma zapisane hasło użytkownika. Windows zapyta o nie w oddzielnym oknie.

.PARAMETER CurrentSessionOnly
Sprawdza tylko aktualną sesję, bez tworzenia zadań. Nie wymaga uprawnień administratora.

.EXAMPLE
.\Test-Sessions.ps1
#>
param(
	[string]$Services,
	[switch]$WithPassword,
	[switch]$CurrentSessionOnly
)
$ErrorActionPreference = 'Stop'

$TIMEOUT = 120                       # sekundy: najdłuższy czas oczekiwania na wynik jednego wariantu
$TASK_PATH = '\KSeF.Services.Tests\' # folder w Harmonogramie zadań
$SYSTEM = 'S-1-5-18'; $LOCAL_SERVICE = 'S-1-5-19'; $ADMINISTRATORS = 'S-1-5-32-544'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$me = $identity.User.Value
$tests = Split-Path $PSScriptRoot
$solution = Split-Path $tests

#--- Sprawdzenie warunków ---
if (-not $CurrentSessionOnly) {
	if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.SecurityIdentifier]$ADMINISTRATORS)) {
		throw 'Uruchom ten skrypt w PowerShellu otwartym jako administrator (albo użyj parametru -CurrentSessionOnly).'
	}
	# Warianty "zwykła sesja" wymagają, aby konto administratora było tym, które jest zalogowane na pulpicie:
	$shells = Get-CimInstance Win32_Process -Filter "Name = 'explorer.exe'" | ForEach-Object { (Invoke-CimMethod $_ -MethodName GetOwnerSid).Sid }
	if ($shells -notcontains $me) { throw "Konto $($identity.Name) nie jest zalogowane na pulpicie. Uruchom skrypt na koncie, którego używasz na co dzień." }
}
# Zwraca folder z najnowszą kompilacją projektu (Debug lub Release, net48 lub net9.0)
function Find-Build([string]$Project) {
	# W net48 nie ma pliku *.dll, a w net9.0 data *.exe nie zawsze zmienia się po kompilacji
	$newest = 'Release', 'Debug' | ForEach-Object { "$_\net48\$Project.exe", "$_\net9.0\$Project.dll" } |
		ForEach-Object { Join-Path $solution "$Project\bin\$_" } | Where-Object { Test-Path $_ } | Get-Item | Sort-Object LastWriteTime | Select-Object -Last 1
	if (-not $newest) { throw "Nie znaleziono skompilowanego programu $Project. Skompiluj najpierw całe rozwiązanie: dotnet build KSeF-API.sln" }
	return $newest.DirectoryName
}
if (-not $Services) { $Services = Find-Build 'KSeF.Services' }
$clientBuild = Find-Build 'KSeF.Services.SessionClient'
$keys = Join-Path $tests 'data\certs\PublicCertificates.json'
if (-not (Test-Path $keys)) { throw "Brak pliku $keys. Utworzy go jednorazowe wykonanie testów: dotnet test KSeF.Services.Tests" }

$credential = $null
if ($WithPassword -and -not $CurrentSessionOnly) { $credential = Get-Credential -UserName $identity.Name -Message 'Hasło do zadania w Harmonogramie' }

#--- Folder roboczy ---
# Inne konta nie mają dostępu do profilu użytkownika, dlatego wszystko, czego potrzebują, kopiujemy do ProgramData.
$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$root = if ($CurrentSessionOnly) { $env:TEMP } else { $env:ProgramData }
$work = Join-Path $root "KSeF.Services.Tests_$([guid]::NewGuid().ToString('N'))"
$bin = Join-Path $work 'bin'
$clientExe = Join-Path $work 'client\KSeF.Services.SessionClient.exe'
$shared = Join-Path $work 'dapi.txt'
$script:counter = 0
$script:results = @()

function Grant-Access([string]$Path, [string[]]$Rights) {
	& icacls.exe $Path /inheritance:r /grant:r $Rights /Q | Out-Null
	if ($LASTEXITCODE -ne 0) { throw "Nie można ustawić uprawnień do folderu $Path" }
}

# Tworzy oddzielny folder danych dla każdego uruchomienia klienta
function New-DataFolder([string]$Account) {
	$script:counter++
	$folder = Join-Path $work ('{0:00}' -f $script:counter)
	New-Item -ItemType Directory (Join-Path $folder 'certs') | Out-Null
	Copy-Item $keys (Join-Path $folder 'certs')
	# LOCAL SERVICE może zapisywać tylko w swoim folderze:
	if ($Account -eq $LOCAL_SERVICE) { & icacls.exe $folder /grant "*${LOCAL_SERVICE}:(OI)(CI)M" /Q | Out-Null }
	return $folder
}

#--- Uruchamianie klienta ---
# Konto i sposób logowania, z którym ma działać klient
function New-Account([string]$Id, [string]$LogonType, [string]$RunLevel = 'Limited') {
	return @{ Id = $Id; LogonType = $LogonType; RunLevel = $RunLevel }
}

# Uruchamia klienta i od razu wraca. Zwraca ścieżkę pliku, który pojawi się po zakończeniu jego pracy
function Start-Client([hashtable]$Account, [string]$Mode, [string]$Extra = '') {
	$folder = New-DataFolder $Account.Id
	$out = Join-Path $folder 'wynik.txt'
	$arguments = "--mode $Mode --services `"$bin`" --data `"$folder`" --out `"$out`" $Extra"
	if ($CurrentSessionOnly) {
		Start-Process $clientExe $arguments
		return $out
	}
	$task = @{
		TaskPath = $TASK_PATH
		TaskName = "{0:00}_{1}" -f $script:counter, $Mode
		Action   = New-ScheduledTaskAction -Execute $clientExe -Argument $arguments
		Settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 5)
	}
	if ($Account.LogonType -eq 'Password') {
		$task.User = $credential.UserName
		$task.Password = $credential.GetNetworkCredential().Password
		$task.RunLevel = $Account.RunLevel
	}
	else { $task.Principal = New-ScheduledTaskPrincipal -UserId $Account.Id -LogonType $Account.LogonType -RunLevel $Account.RunLevel }
	Register-ScheduledTask @task | Out-Null
	Start-ScheduledTask -TaskPath $TASK_PATH -TaskName $task.TaskName
	return $out
}

# Czeka na wyniki klienta. Zwraca listę obiektów: Status, Name, Details
function Receive-Result([string]$Path) {
	$limit = (Get-Date).AddSeconds($TIMEOUT)
	while (-not (Test-Path $Path) -and (Get-Date) -lt $limit) { Start-Sleep -Milliseconds 200 }
	$file = $Path
	if (-not (Test-Path $Path)) { $file = "$Path.tmp" } # niepełne wyniki
	if (Test-Path $file) {
		Get-Content $file -Encoding UTF8 | ForEach-Object {
			$status, $name, $details = $_ -split "`t", 3
			[pscustomobject]@{ Status = $status; Name = $name; Details = $details }
		}
	}
	if ($file -ne $Path) { [pscustomobject]@{ Status = 'ZLE'; Name = 'Klient'; Details = "nie zakończył pracy w ciągu $TIMEOUT s" } }
}

# Kończy procesy, które pozostały po tym teście (tylko te uruchomione z folderu roboczego)
function Stop-Leftovers {
	Get-CimInstance Win32_Process -Filter "Name = 'KSeF.Services.exe' OR Name = 'KSeF.Services.SessionClient.exe'" |
		Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($work) } |
		ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}

function Write-Report([string]$Text, [string]$Color = 'Gray') {
	$script:results += $Text
	Write-Host $Text -ForegroundColor $Color
}

#--- Warianty ---
# Klient i serwer na tym samym koncie: wszystko powinno działać
function Test-Account([string]$Title, [hashtable]$Account, [switch]$UseShared) {
	Write-Report "`r`n$Title" 'White'
	$extra = if ($UseShared) { "--shared `"$shared`"" } else { '' }
	try { $rows = Receive-Result (Start-Client $Account 'check' $extra) }
	catch { $rows = [pscustomobject]@{ Status = 'ZLE'; Name = 'Uruchomienie zadania'; Details = $_.Exception.Message } }
	finally { Stop-Leftovers }
	foreach ($row in $rows) {
		if ($row.Status -eq 'ZLE') { $script:failed++ }
		$color = switch ($row.Status) { 'OK' { 'Green' } 'ZLE' { 'Red' } default { 'Gray' } }
		Write-Report ('  {0,-5} {1,-45} {2}' -f $row.Status, $row.Name, $row.Details) $color
	}
}

# Klient próbuje otworzyć potoki serwera, który działa z innymi uprawnieniami. Tu nie ma oceny OK/ZLE, tylko stan faktyczny
function Test-Access([string]$Title, [hashtable]$Server, [hashtable]$Client, [string]$Expected) {
	Write-Report "`r`n$Title" 'White'
	$prefix = 'SessionTest' + [guid]::NewGuid().ToString('N')
	try {
		Start-Client $Server 'server' "--prefix $prefix" | Out-Null
		$rows = Receive-Result (Start-Client $Client 'probe' "--prefix $prefix")
	}
	catch { $rows = [pscustomobject]@{ Status = 'ZLE'; Name = 'Uruchomienie zadania'; Details = $_.Exception.Message } }
	finally { Stop-Leftovers }
	foreach ($row in $rows) {
		if ($row.Status -eq 'ZLE') { $script:failed++ }
		$color = if ($row.Status -eq 'ZLE') { 'Red' } else { 'Gray' }
		Write-Report ('  {0,-5} {1,-45} {2}' -f $row.Status, $row.Name, $row.Details) $color
	}
	Write-Report "        (oczekiwany wynik: $Expected)"
}

$script:failed = 0
$logs = Join-Path $tests "data\session0\$stamp"
try {
	New-Item -ItemType Directory $work | Out-Null
	if (-not $CurrentSessionOnly) {
		Grant-Access $work "*${SYSTEM}:(OI)(CI)F", "*${ADMINISTRATORS}:(OI)(CI)F", "*${me}:(OI)(CI)M", "*${LOCAL_SERVICE}:(OI)(CI)RX"
	}
	New-Item -ItemType Directory $bin | Out-Null
	Get-ChildItem $Services | Where-Object { $_.Name -notin 'publish', 'win-x64' } | Copy-Item -Destination $bin -Recurse
	Copy-Item $clientBuild (Split-Path $clientExe) -Recurse

	$version = (Get-Item (Join-Path $bin 'KSeF.Services.exe')).VersionInfo
	Write-Report "KSeF.Services $($version.ProductVersion), $(Get-Date -Format 'yyyy-MM-dd HH:mm')"
	Write-Report $Services

	$user = New-Account $me 'Interactive'
	if ($CurrentSessionOnly) {
		Test-Account 'Aktualna sesja' $user -UseShared
		Test-Access 'Serwer i klient w aktualnej sesji' $user $user 'DOSTĘP do obu potoków'
	}
	else {
		$admin = New-Account $me 'Interactive' 'Highest'
		$background = New-Account $me 'S4U'
		Test-Account 'Konto użytkownika, zwykła sesja' $user -UseShared
		Test-Account 'Konto użytkownika, sesja 0, zadanie bez zapisanego hasła' $background -UseShared
		if ($credential) { Test-Account 'Konto użytkownika, sesja 0, zadanie z zapisanym hasłem' (New-Account $me 'Password') -UseShared }
		Test-Account 'Konto SYSTEM' (New-Account $SYSTEM 'ServiceAccount' 'Highest')

		Test-Access 'Serwer: użytkownik, klient: LOCAL SERVICE (obce konto)' $user (New-Account $LOCAL_SERVICE 'ServiceAccount') 'ODMOWA'
		Test-Access 'Serwer: sesja 0, klient: zwykła sesja tego samego użytkownika' $background $user 'ODMOWA, bo zadanie w sesji 0 ma uprawnienia administratora'
		Test-Access 'Serwer: administrator, klient: zwykłe uprawnienia (to samo konto)' $admin $user 'ODMOWA'
		Test-Access 'Serwer: zwykłe uprawnienia, klient: administrator (to samo konto)' $user $admin 'DOSTĘP do obu potoków'
	}
	Write-Report "`r`nBłędów: $script:failed" $(if ($script:failed) { 'Red' } else { 'Green' })
}
finally {
	Stop-Leftovers
	if (-not $CurrentSessionOnly) {
		Get-ScheduledTask -TaskPath $TASK_PATH -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false
		try {
			$scheduler = New-Object -ComObject Schedule.Service
			$scheduler.Connect()
			$scheduler.GetFolder('\').DeleteFolder($TASK_PATH.Trim('\'), 0)
		} catch { } # folderu mogło jeszcze nie być
	}
	# Wyniki i dzienniki programu zachowujemy w folderze danych testów (ignorowanym przez Git):
	New-Item -ItemType Directory $logs -Force | Out-Null
	$script:results | Out-File (Join-Path $logs 'wyniki.txt') -Encoding utf8
	if (Test-Path $work) {
		foreach ($log in Get-ChildItem $work -Recurse -Filter '*.txt' | Where-Object { $_.Directory.Name -eq 'logs' }) {
			Copy-Item $log.FullName (Join-Path $logs "$($log.Directory.Parent.Name)_$($log.Name)") -ErrorAction SilentlyContinue
		}
		Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
		if (Test-Path $work) { Write-Warning "Nie udało się usunąć folderu $work" }
	}
	Write-Host "Wyniki: $(Join-Path $logs 'wyniki.txt')"
}
exit [int]($script:failed -gt 0)
