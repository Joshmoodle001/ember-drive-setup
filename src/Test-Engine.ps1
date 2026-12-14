# Engine guard tests. All disk operations, including clear and initialize, are mocked.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$t=$null;$e=$null
$path=Join-Path $PSScriptRoot 'Engine.ps1'
$ast=[Management.Automation.Language.Parser]::ParseFile($path,[ref]$t,[ref]$e)
if ($e.Count) { throw ($e -join [char]10) }
foreach ($f in $ast.EndBlock.Statements | Where-Object {$_.GetType().Name -eq 'FunctionDefinitionAst'}) {
    . ([scriptblock]::Create($f.Extent.Text))
}
$script:count=0
$script:logDir=''
$script:eraseStarted=$false
$script:verifiedIso=''
function Check([bool]$value,[string]$name) {
    if(-not $value) {throw "FAIL $name"}
    Write-Output "PASS $name"
    $script:count++
}
function Reject([scriptblock]$fn,[string]$match,[string]$name) {
    $s=''
    try {$null=& $fn} catch {$s=$_.Exception.Message}
    Check ($s -like "*$match*") $name
}
function Fake-Disk([int]$n,[string]$serial,[string]$bus,[long]$size) {
    return [pscustomobject]@{Number=$n;FriendlyName='Example drive';SerialNumber=$serial;UniqueId='';Path="device-$n";BusType=$bus;Size=$size;
        IsBoot=$false;IsSystem=$false;IsOffline=$false;IsReadOnly=$false;HealthStatus='Healthy';OperationalStatus='Online';PartitionStyle='GPT'}
}
$os=Fake-Disk 0 'OS123' 'NVMe' 512000000000
$os.IsBoot=$true
$efiDisk=Fake-Disk 1 'EFI123' 'NVMe' 512000000000
$ssd=Fake-Disk 2 'SSD123' 'SATA' 240000000000
$usb=Fake-Disk 3 'USB123' 'USB' 32000000000
$script:driveList=@($os,$efiDisk,$ssd,$usb)
$script:parts=@(
    [pscustomobject]@{DiskNumber=0;PartitionNumber=3;DriveLetter='C';IsBoot=$true;IsSystem=$false;Offset=1024;Size=200GB;Type='Basic'},
    [pscustomobject]@{DiskNumber=1;PartitionNumber=1;DriveLetter='F';IsBoot=$false;IsSystem=$true;Offset=1024;Size=320MB;Type='System'},
    [pscustomobject]@{DiskNumber=2;PartitionNumber=1;DriveLetter='E';IsBoot=$false;IsSystem=$false;Offset=1024;Size=200GB;Type='Basic'},
    [pscustomobject]@{DiskNumber=3;PartitionNumber=1;DriveLetter='G';IsBoot=$false;IsSystem=$false;Offset=1024;Size=16GB;Type='Basic'}
)
function Get-Disk { $script:driveList }
function Get-Partition {
    param($DriveLetter,$DiskNumber,$PartitionNumber)
    if ($DriveLetter) { return ($script:parts | Where-Object { $_.DriveLetter -eq $DriveLetter }) }
    if ($PSBoundParameters.ContainsKey('DiskNumber')) {
        return ($script:parts | Where-Object { $_.DiskNumber -eq $DiskNumber -and $_.PartitionNumber -eq $PartitionNumber })
    }
    return $script:parts
}
function Get-CimInstance { param($unused) }
function Native-Path([string]$Name) { return 'Fake-Reagent' }
function Fake-Reagent { $global:LASTEXITCODE=0; 'Windows RE: \\?\GLOBALROOT\device\harddisk4\partition1\Recovery\WindowsRE' }
$script:file=[pscustomobject]@{FullName='C:\Install.iso';Length=6500000000;LastWriteTimeUtc=[datetime]'2026-12-10T00:00:00'}
function Local-File([string]$Path) {
    if ($Path -eq 'C:\Install.iso') {return $script:file}
    return [pscustomobject]@{FullName=$Path}
}
function Local-Entry([string]$Path,[switch]$Directory) { return [pscustomobject]@{FullName=$Path} }
function Get-WindowsImage { param($ImagePath,$Index); return [pscustomobject]@{Architecture=9;Version='10.0.26100';ImageSize=24GB;ImageName='Windows 11 Pro'} }
function Get-DiskImage { param($ImagePath); return [pscustomobject]@{Attached=$true} }
$script:isoDrive='J'
function Get-Volume { param([Parameter(ValueFromPipeline=$true)]$DiskImage); process { [pscustomobject]@{DriveLetter=$script:isoDrive} } }
function Step { param($Message,$Percent) }
$env:LOCALAPPDATA='C:\Users\Josh\AppData\Local'
$env:SystemDrive='C:'
$script:clears=0
$script:initializes=0
function Clear-Disk { [CmdletBinding(SupportsShouldProcess=$true)]param($InputObject,[switch]$RemoveOEM,[switch]$RemoveData)
    $script:clears++; $InputObject.PartitionStyle='RAW' }
function Initialize-Disk { [CmdletBinding(SupportsShouldProcess=$true)]param($InputObject,$PartitionStyle)
    $script:initializes++; $InputObject.PartitionStyle=$PartitionStyle }
$protected=@(Protected-Disks 'C:\DriveSetup.exe' 'C:\Install.iso')
Check (($protected -join ',') -eq '0,1,4') 'protect Windows, separate EFI and WinRE disk'
Check ((Block-Reason $os $script:driveList @()) -like 'Protected*') 'block current Windows without explicit list'
Check ((Block-Reason $efiDisk $script:driveList $protected) -like 'Protected*') 'block current EFI on another disk'
Check ((Block-Reason $ssd $script:driveList $protected) -eq '') 'eligible internal disk'
Check ((Block-Reason $usb $script:driveList $protected) -eq '') 'eligible USB Setup disk'
Check ((Block-Reason $usb $script:driveList @(3)) -like 'Protected*') 'block USB carrying ISO or launcher'
$other=Fake-Disk 5 'USB123' 'USB' 32000000000
Check ((Block-Reason $usb @($script:driveList+$other) $protected) -like '*ambiguous*') 'block duplicate USB identity'
$other.SerialNumber='0'
Check ((Block-Reason $other @($script:driveList+$other) $protected) -like '*ambiguous*') 'block missing USB identity'
$other.UniqueId='unique'
Check ((Block-Reason $other @($script:driveList+$other) $protected) -eq '') 'allow a distinct device-reported ID'
$iso=[pscustomobject]@{file=($script:file.PSObject.Copy());root=(Join-Path ([IO.Path]::GetTempPath()) ('DriveSetup-Test-'+[Guid]::NewGuid().ToString('N')));letter='J';payload='J:\sources\install.wim';images=@([pscustomobject]@{ImageIndex=1})}
$r=[pscustomobject]@{appPath='C:\DriveSetup.exe';number=2;key=(Device-Key $ssd);index=1;confirmation='';digest=''}
$p=Read-Plan $r $iso
Check ($p.mode -eq 'Install Windows to a spare drive' -and $p.edition -eq 'Windows 11 Pro') 'internal mode and selected edition'
$r.digest=$p.digest
Reject { Begin-Layout $r $iso $p } 'confirmation' 'declining confirmation cannot touch partition table'
$r.confirmation='ERASE DISK 3'
Reject { Begin-Layout $r $iso $p } 'confirmation' 'incorrect disk phrase cannot erase'
$r.confirmation='ERASE DISK 2'
$oldKey=$r.key
$ssd.Path='swapped'
Reject { Begin-Layout $r $iso $p } 'changed or disconnected' 'swapped disk stops before erase'
$ssd.Path='device-2'
$script:parts[2].Size+=1GB
Reject { Begin-Layout $r $iso $p } 'confirmation' 'changed partition layout invalidates confirmation'
$script:parts[2].Size-=1GB
$script:parts[2].IsSystem=$true
Reject { Begin-Layout $r $iso $p } 'Protected' 'new live system role blocks erase'
$script:parts[2].IsSystem=$false
$script:isoDrive='K'
Reject { Begin-Layout $r $iso $p } 'mounted ISO drive changed' 'changed ISO mount blocks erase'
$script:isoDrive='J'
$script:file=[pscustomobject]@{FullName='C:\Install.iso';Length=6500000001;LastWriteTimeUtc=[datetime]'2026-12-10T00:00:00'}
Reject { Begin-Layout $r $iso $p } 'ISO changed' 'changed ISO file blocks erase'
$script:file=$iso.file
Check ($script:clears -eq 0 -and $script:initializes -eq 0) 'all rejected operations made zero writes'
$null=Begin-Layout $r $iso $p
Check ($script:clears -eq 1 -and $script:initializes -eq 1) 'valid internal approval reaches exactly one simulated erase and initialization'
$r.number=3;$r.key=Device-Key $usb;$r.index=0
$p=Read-Plan $r $iso
Check ($p.usb -and $p.edition -like 'All editions*' -and $p.mode -like '*Setup USB') 'USB mode is setup media, not Windows To Go'
$r.confirmation='ERASE DISK 3';$r.digest=$p.digest
$null=Begin-Layout $r $iso $p
Check ($script:clears -eq 2 -and $script:initializes -eq 2) 'valid USB approval reaches only its own simulated erase'
$r.number=2;$r.key=Device-Key $ssd
Reject { Read-Plan $r $iso } 'Choose a Windows edition' 'all-editions cannot be selected for an internal install'
Check ((Volume-Letter $script:parts[2] @{number=2;key=(Device-Key $ssd);protected=$protected}) -eq 'E:') 'target letters resolve back to intended hardware'
$bad=[pscustomobject]@{PartitionNumber=1;Offset=999}
Reject { Volume-Letter $bad @{number=2;key=(Device-Key $ssd);protected=$protected} } 'verify the target' 'stale partition position rejected'

$checksBeforeExtras=$script:clears
$blank=Read-SetupOptions @{} $true
Check (-not $blank.skipTpm -and -not $blank.localName -and -not $blank.expectedSha256) 'default is standard, no added credentials'
Reject { Read-SetupOptions @{skipTpm='false'} $true } 'Invalid TPM' 'requires a real Boolean'
Reject { Read-SetupOptions @{skipTpm=$true} $false } 'only for bootable USB' 'TPM compatibility branch cannot run on internal target'
Check ((Read-SetupOptions @{skipTpm=$true} $true).skipTpm) 'USB compatibility is explicitly opted in'
Reject { Read-SetupOptions @{localName='Administrator';localPassword='TestPhrase!482'} $true } 'different local account' 'reject built-in account names'
Reject { Read-SetupOptions @{localName='bad.';localPassword='TestPhrase!482'} $true } 'different local account' 'reject ambiguous trailing period'
Reject { Read-SetupOptions @{localName='DevUser';localPassword='short1!'} $true } 'temporary password' 'reject short password'
Reject { Read-SetupOptions @{localName='DevUser';localPassword='DevUserPass#482'} $true } 'temporary password' 'reject password containing account name'
Reject { Read-SetupOptions @{localPassword='TestPhrase!482'} $true } 'requires a local account name' 'reject orphan password'
Reject { Read-SetupOptions @{expectedSha256='F00'} $true } '64 hexadecimal' 'reject partial checksum'
$samplePassword='TestPhrase<&!482'
$valid=Read-SetupOptions @{localName='BenchUser';localPassword=$samplePassword;expectedSha256=('a'*64)} $true
Check ($valid.expectedSha256 -ceq ('A'*64)) 'normalize the supplied checksum'
$answer=New-Unattend $valid
Check ($answer -is [xml]) 'build a structured XML answer'
$ns=[Xml.XmlNamespaceManager]::new($answer.NameTable)
$ns.AddNamespace('u','urn:schemas-microsoft-com:unattend')
Check ($null -ne $answer.SelectSingleNode('//u:settings[@pass="oobeSystem"]',$ns)) 'answer contains only an OOBE pass'
Check ($answer.SelectSingleNode('//u:LocalAccount/u:Name',$ns).InnerText -ceq 'BenchUser') 'local account name round trips'
Check ($answer.SelectSingleNode('//u:HideOnlineAccountScreens',$ns).InnerText -ceq 'true') 'skip online account signup in OOBE'
Check ($answer.SelectSingleNode('//u:HideWirelessSetupInOOBE',$ns).InnerText -ceq 'true') 'skip the OOBE wireless page'
$stored=$answer.SelectSingleNode('//u:LocalAccount/u:Password/u:Value',$ns).InnerText
Check ([Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($stored)) -ceq ($samplePassword+'Password')) 'round trip reversible Windows answer password form'
Check (-not $answer.OuterXml.Contains($samplePassword)) 'literal password not in answer XML'
Check ($null -eq $answer.SelectSingleNode('//u:AutoLogon|//u:DiskConfiguration|//u:InstallTo|//u:HideEULAPage',$ns)) 'no auto-login, automatic USB erase or license acceptance in answer'
Check ($null -eq (New-Unattend $blank)) 'do not create an answer for standard installation'
$r.number=3;$r.key=Device-Key $usb;$r.index=0;$r.confirmation='ERASE DISK 3'
$r | Add-Member -NotePropertyName skipTpm -NotePropertyValue $false
$p0=Read-Plan $r $iso
$r.digest=$p0.digest
$r.skipTpm=$true
Reject { Begin-Layout $r $iso $p0 } 'confirmation' 'changing TPM option invalidates erase confirmation'
$r.skipTpm=$false
$r | Add-Member -NotePropertyName localName -NotePropertyValue 'BenchUser'
$r | Add-Member -NotePropertyName localPassword -NotePropertyValue $samplePassword
Reject { Begin-Layout $r $iso $p0 } 'confirmation' 'adding a local account invalidates erase confirmation'
Check ($script:clears -eq $checksBeforeExtras) 'all additional rejected cases made zero disk writes'
$commands=@($ast.FindAll({param($n) $n -is [Management.Automation.Language.CommandAst]},$true))
Check (@($commands | Where-Object GetCommandName -eq 'Clear-Disk').Count -eq 0) 'PowerShell command AST loaded'
Check (@($commands | Where-Object {$_.GetCommandName() -eq 'Clear-Disk'}).Count -eq 1) 'single guarded physical erase command'
Check (@($commands | Where-Object {$_.GetCommandName() -eq 'Restart-Computer'}).Count -eq 0) 'no automatic reboot'
"PASS $script:count tests; no real disks touched"

