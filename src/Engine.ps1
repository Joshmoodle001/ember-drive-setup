# Drive Setup engine. Fixed operations, structured stdin, no dynamic commands from UI inputs.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$script:logDir=''
$script:mountedByUs=''
$script:eraseStarted=$false
$script:tempLetters=@()
$script:currentPlan=$null
$script:verifiedIso=''
$script:keepStage=$false
$script:efi='{C12A7328-F81F-11D2-BA4B-00A0C93EC93B}'
$script:msr='{E3C9E316-0B5C-4DB8-817D-F92DF00215AE}'
$script:recovery='{DE94BBA4-06D1-4D40-A16A-BFD50179D6AC}'

function Emit {
    param([string]$Kind,$Payload)
    $json=ConvertTo-Json -InputObject $Payload -Compress -Depth 8
    [Console]::WriteLine("$Kind "+[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json)))
}
function Step {
    param([string]$Message,[int]$Percent=-1)
    if ($script:logDir) { Add-Content -LiteralPath (Join-Path $script:logDir 'Setup.log') -Value ("{0:s}  {1}" -f (Get-Date),$Message) }
    Emit 'STATUS' @{message=$Message;percent=$Percent}
}
function Local-Entry {
    param([string]$Path,[switch]$Directory)
    if ($Path -notmatch '^[A-Za-z]:\\') { throw 'Choose a regular local file, not a network path.' }
    $item=Get-Item -LiteralPath ([IO.Path]::GetFullPath($Path)) -Force
    if (($Directory -and $item -isnot [IO.DirectoryInfo]) -or (-not $Directory -and $item -isnot [IO.FileInfo])) {
        throw 'This path is not the required local file or directory.'
    }
    $c=$item
    while ($null -ne $c) {
        if ($c.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Move the file to a regular local folder, not a cloud placeholder or mounted folder.' }
        if ($c -is [IO.FileInfo]) { $c=$c.Directory } else { $c=$c.Parent }
    }
    return $item
}
function Local-File { param([string]$Path) return (Local-Entry $Path) }
function Disk-Of {
    param([string]$Path)
    if ($Path -notmatch '^[A-Za-z]:\\') { throw 'A source or system path is not on an identifiable local disk.' }
    $p=@(Get-Partition -DriveLetter ([char]$Path[0]))
    if ($p.Count -ne 1) { throw "Could not verify physical disk for drive $($Path[0]):" }
    return [int]$p[0].DiskNumber
}
function Native-Path {
    param([string]$Name)
    return (Join-Path (Join-Path $env:windir 'System32') $Name)
}
function Protected-Disks {
    param([string]$AppPath,[string]$IsoPath='')
    $ids=@(
        Disk-Of "$env:SystemDrive\"
        Disk-Of $AppPath
        Disk-Of (Local-Entry $env:LOCALAPPDATA -Directory).FullName
        Get-Disk | Where-Object { $_.IsBoot -or $_.IsSystem } | ForEach-Object { [int]$_.Number }
        Get-Partition | Where-Object { $_.IsBoot -or $_.IsSystem } | ForEach-Object { [int]$_.DiskNumber }
    )
    if ($IsoPath) { $ids+=Disk-Of $IsoPath }
    foreach ($pf in @(Get-CimInstance Win32_PageFileUsage)) { $ids+=Disk-Of $pf.Name }
    $re=@(& (Native-Path 'reagentc.exe') /info)
    if ($LASTEXITCODE -ne 0) { throw 'Could not verify where the running system keeps its recovery files.' }
    foreach ($m in [regex]::Matches(($re -join [char]10),'(?i)harddisk(\d+)\\partition\d+')) { $ids += [int]$m.Groups[1].Value }
    return @($ids | Sort-Object -Unique)
}
function Hash-Fields {
    param([object[]]$Fields)
    $json=ConvertTo-Json -InputObject $Fields -Compress -Depth 5
    $sha=[Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($json)))).Replace('-','') }
    finally { $sha.Dispose() }
}
function Hardware-Id {
    param($Disk)
    $serial=([string]$Disk.SerialNumber).Trim()
    if ($serial -match '^(0+|unknown|none|n/a)$') { $serial='' }
    if ($serial) { return ('S:'+$serial) }
    $id=([string]$Disk.UniqueId).Trim()
    if ($id -and $id -notmatch '^(0+|unknown|none|n/a)$') { return ('U:'+$id) }
    return ''
}
function Same-Hardware {
    param($A,$B)
    $aId=Hardware-Id $A
    return ($aId -and $aId -eq (Hardware-Id $B) -and [string]$A.FriendlyName -eq [string]$B.FriendlyName -and
        [uint64]$A.Size -eq [uint64]$B.Size -and [string]$A.BusType -eq [string]$B.BusType)
}
function Device-Key {
    param($Disk)
    return (Hash-Fields @([int]$Disk.Number,(Hardware-Id $Disk),[string]$Disk.FriendlyName,[uint64]$Disk.Size,[string]$Disk.Path,[string]$Disk.BusType))
}
function Block-Reason {
    param($Disk,[object[]]$All,[int[]]$Protected)
    if ([int]$Disk.Number -in $Protected -or $Disk.IsBoot -or $Disk.IsSystem) { return 'Protected: system, recovery, page file, ISO, or this app.' }
    if ($Disk.IsOffline -or $Disk.IsReadOnly) { return 'Offline or read-only.' }
    if ([string]$Disk.BusType -notin @('ATA','SATA','SAS','NVMe','USB')) { return 'Unsupported bus. RAID, virtual and pooled disks are excluded.' }
    if ([string]$Disk.HealthStatus -ne 'Healthy' -or @($Disk.OperationalStatus) -notcontains 'Online') { return 'Disk is not healthy and online.' }
    if (-not (Hardware-Id $Disk) -or [string]::IsNullOrWhiteSpace($Disk.Path) -or
        @($All | Where-Object { Same-Hardware $Disk $_ }).Count -ne 1) { return 'Disk identity is missing or ambiguous.' }
    $min=64000000000
    if ([string]$Disk.BusType -eq 'USB') { $min=7800000000 }
    if ([uint64]$Disk.Size -lt $min) { return 'Not enough disk capacity.' }
    return ''
}
function Disk-Partitions {
    param([int]$Number)
    return @(Get-Partition | Where-Object { [int]$_.DiskNumber -eq $Number } | Sort-Object PartitionNumber)
}
function Find-Selected {
    param([int]$Number,[string]$Key,[int[]]$Protected)
    $all=@(Get-Disk)
    $match=@($all | Where-Object { [int]$_.Number -eq $Number -and (Device-Key $_) -ceq $Key })
    if ($match.Count -ne 1) { throw 'Selected physical disk changed or disconnected. Refresh devices and preview again.' }
    $partProtected=@(Get-Partition | Where-Object { $_.IsBoot -or $_.IsSystem } | ForEach-Object { [int]$_.DiskNumber })
    $reason=Block-Reason $match[0] $all @($Protected+$partProtected)
    if ($reason) { throw $reason }
    return $match[0]
}
function Volume-Letter {
    param($Part,$Plan)
    $null=Find-Selected $Plan.number $Plan.key $Plan.protected
    $p=Get-Partition -DiskNumber $Plan.number -PartitionNumber $Part.PartitionNumber
    if ($p.Offset -ne $Part.Offset -or [string]$p.DriveLetter -notmatch '^[A-Za-z]$') { throw 'Could not verify the target partition.' }
    $l='{0}:' -f $p.DriveLetter
    if ((Disk-Of "$l\") -ne $Plan.number) { throw 'The drive letter moved to another disk.' }
    return $l
}
function Ensure-Letter {
    param($Part)
    if ([string]$Part.DriveLetter -notmatch '^[A-Za-z]$') { $null=Add-PartitionAccessPath -InputObject $Part -AssignDriveLetter }
    return (Get-Partition -DiskNumber $Part.DiskNumber -PartitionNumber $Part.PartitionNumber)
}
function Open-Iso {
    param([string]$Path)
    $file=Local-File $Path
    if ($file.Extension -ine '.iso') { throw 'Select an official Windows 11 .iso file.' }
    $image=Get-DiskImage -ImagePath $file.FullName
    if (-not $image.Attached) {
        $image=Mount-DiskImage -ImagePath $file.FullName -StorageType ISO -Access ReadOnly -PassThru
        $script:mountedByUs=$file.FullName
    }
    $v=@($image | Get-Volume | Where-Object { $_.DriveLetter })
    if ($v.Count -ne 1) { throw 'The ISO did not mount as one readable DVD.' }
    $root='{0}:\' -f $v[0].DriveLetter
    $payload=Join-Path $root 'sources\install.wim'
    if (-not (Test-Path -LiteralPath $payload -PathType Leaf)) { $payload=Join-Path $root 'sources\install.esd' }
    if (-not (Test-Path -LiteralPath $payload -PathType Leaf)) { throw 'No install.wim or install.esd was found.' }
    $items=@(Get-WindowsImage -ImagePath $payload)
    if (-not $items.Count) { throw 'No editions were readable in this ISO.' }
    $first=Get-WindowsImage -ImagePath $payload -Index ([int]$items[0].ImageIndex)
    if ([string]$first.Architecture -notin @('9','AMD64','x64') -or ([version]$first.Version).Build -lt 22000 -or [string]$first.ImageName -notmatch 'Windows 11') {
        throw 'Use a Windows 11 x64 ISO. Server, Windows 10 and ARM64 are not supported.'
    }
    return [pscustomobject]@{file=$file;root=$root;letter=[string]$v[0].DriveLetter;payload=$payload;images=$items;version=[string]$first.Version}
}
function Request-Field {
    param($Request,[string]$Name)
    if ($Request -is [Collections.IDictionary]) { return $Request[$Name] }
    $property=$Request.PSObject.Properties[$Name]
    if ($null -ne $property) { return $property.Value }
    return $null
}
function Read-SetupOptions {
    param($Request,[bool]$Usb)
    $flag=Request-Field $Request 'skipTpm'
    if ($null -ne $flag -and $flag -isnot [bool]) { throw 'Invalid TPM compatibility option.' }
    $skip=[bool]$flag
    if ($skip -and -not $Usb) { throw 'The TPM setup option is only for bootable USB media.' }
    $name=[string](Request-Field $Request 'localName')
    $password=[string](Request-Field $Request 'localPassword')
    $hash=([string](Request-Field $Request 'expectedSha256')).Trim().ToUpperInvariant()
    if ($hash -and $hash -cnotmatch '^[0-9A-F]{64}$') { throw 'Enter all 64 hexadecimal characters from the official ISO SHA-256, or leave it blank.' }
    if ($password -and -not $name) { throw 'A temporary local password requires a local account name.' }
    if ($name) {
        if ($name -cnotmatch '^[A-Za-z0-9][A-Za-z0-9_.-]{0,19}$' -or $name.EndsWith('.') -or
            $name -match '^(Administrator|Administrators|Guest|Guests|DefaultAccount|WDAGUtilityAccount|defaultuser0|SYSTEM|Users|None|Everyone|LocalService|NetworkService|Support_388945a0)$') {
            throw 'Choose a different local account name: 1–20 letters, numbers, periods, underscores or hyphens, starting with a letter or number.'
        }
        $classes=@('(?-i)[a-z]','(?-i)[A-Z]','[0-9]','[^A-Za-z0-9 ]')
        $categoryCount=@($classes | Where-Object { $password -cmatch $_ }).Count
        if ($password.Length -lt 12 -or $password.Length -gt 64 -or $password -cnotmatch '^[\x20-\x7E]+$' -or $categoryCount -lt 3 -or
            ($name.Length -ge 3 -and $password.IndexOf($name,[StringComparison]::OrdinalIgnoreCase) -ge 0)) {
            throw 'Choose a 12–64 character temporary password using three of lowercase, uppercase, numbers and symbols, excluding the account name.'
        }
    }
    return @{skipTpm=$skip;localName=$name;localPassword=$password;expectedSha256=$hash}
}
function Verify-OptionalHash {
    param($Iso,$Options)
    if (-not $Options.expectedSha256) { return }
    $stat=Local-File $Iso.file.FullName
    $key=Hash-Fields @($stat.FullName,$stat.Length,$stat.LastWriteTimeUtc.Ticks,$Options.expectedSha256)
    if ($script:verifiedIso -ceq $key) { return }
    Step 'Checking the ISO against the SHA-256 you supplied. This may take a minute.'
    $actual=(Get-FileHash -LiteralPath $stat.FullName -Algorithm SHA256).Hash
    $after=Local-File $stat.FullName
    if ($after.Length -ne $stat.Length -or $after.LastWriteTimeUtc -ne $stat.LastWriteTimeUtc -or $actual -cne $Options.expectedSha256) {
        throw 'The ISO did not match the supplied SHA-256. Download a clean copy before using it.'
    }
    $script:verifiedIso=$key
}
function New-Unattend {
    param($Options)
    if (-not $Options.localName) { return $null }
    $xml=[xml]@'
<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
  <settings pass="oobeSystem">
    <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <OOBE>
        <HideOnlineAccountScreens>true</HideOnlineAccountScreens>
        <HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE>
        <ProtectYourPC>3</ProtectYourPC>
      </OOBE>
      <UserAccounts>
        <LocalAccounts>
          <LocalAccount wcm:action="add">
            <Name />
            <Group>Administrators</Group>
            <Password>
              <Value />
              <PlainText>false</PlainText>
            </Password>
          </LocalAccount>
        </LocalAccounts>
      </UserAccounts>
    </component>
  </settings>
</unattend>
'@
    $ns=[Xml.XmlNamespaceManager]::new($xml.NameTable)
    $ns.AddNamespace('u','urn:schemas-microsoft-com:unattend')
    $user=$xml.SelectSingleNode('//u:LocalAccount',$ns)
    $user.SelectSingleNode('u:Name',$ns).InnerText=$Options.localName
    # Windows SIM's hidden local password form is reversible UTF-16LE + "Password", not encryption.
    # Never add the answer to logs, release media, or the host staging folder.
    $user.SelectSingleNode('u:Password/u:Value',$ns).InnerText=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($Options.localPassword+'Password'))
    return ,$xml
}
function Write-NewAnswer {
    param([xml]$Answer,[string]$Destination)
    if ($null -eq $Answer) { return }
    $parent=[IO.Path]::GetDirectoryName($Destination)
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
        $null=New-Item -Path $parent -ItemType Directory
    }
    $null=Local-Entry $parent -Directory
    if (Test-Path -LiteralPath $Destination) { throw 'An existing setup answer file would be replaced. Use clean Microsoft media.' }
    $stream=[IO.File]::Open($Destination,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $Answer.Save($stream); $stream.Flush($true) } finally { $stream.Dispose() }
}
function Reject-EmbeddedAnswers {
    param($Iso)
    foreach ($p in @('autounattend.xml','unattend.xml','sources\autounattend.xml','sources\unattend.xml','sources\$OEM$')) {
        if (Test-Path -LiteralPath (Join-Path $Iso.root $p)) { throw 'This ISO already contains custom setup files. Use a clean official Microsoft ISO.' }
    }
}
function Read-Plan {
    param($Request,$Iso)
    $fresh=Local-File $Iso.file.FullName
    if ($fresh.Length -ne $Iso.file.Length -or $fresh.LastWriteTimeUtc -ne $Iso.file.LastWriteTimeUtc) { throw 'The ISO changed since it was opened.' }
    $protected=@(Protected-Disks (Local-File $Request.appPath).FullName $Iso.file.FullName)
    $d=Find-Selected ([int]$Request.number) ([string]$Request.key) $protected
    $usb=[string]$d.BusType -eq 'USB'
    $options=Read-SetupOptions $Request $usb
    Reject-EmbeddedAnswers $Iso
    if ($options.localName) { if ($null -eq (New-Unattend $options)) { throw 'Could not build a local-account answer file.' } }
    Verify-OptionalHash $Iso $options
    $ix=[int]$Request.index
    $edition='All editions (choose in Windows Setup)'
    if ($ix -ne 0 -or -not $usb) {
        if ($ix -lt 1 -or $ix -notin @($Iso.images.ImageIndex)) { throw 'Choose a Windows edition.' }
        $image=Get-WindowsImage -ImagePath $Iso.payload -Index $ix
        if ([string]$image.Architecture -notin @('9','AMD64','x64') -or ([version]$image.Version).Build -lt 22000 -or [string]$image.ImageName -notmatch 'Windows 11') { throw 'The selected edition is not Windows 11 x64.' }
        $edition=[string]$image.ImageName
        if (-not $usb -and [uint64]$d.Size -lt ([uint64]$image.ImageSize+10GB)) { throw 'The image needs more room on the target drive.' }
    }
    $part=@(Disk-Partitions ([int]$d.Number) | ForEach-Object {
        @{number=[int]$_.PartitionNumber;letter=[string]$_.DriveLetter;type=[string]$_.Type;bytes=[uint64]$_.Size;offset=[uint64]$_.Offset}
    })
    $layout=@($part | ForEach-Object { '{0}:{1}:{2}:{3}:{4}' -f $_.number,$_.letter,$_.type,$_.bytes,$_.offset }) -join '|'
    $mode='Install Windows to a spare drive'
    if ($usb) { $mode='Create a bootable Windows Setup USB' }
    $compatibility=if ($options.skipTpm) { 'USB Windows Setup: bypass TPM check only (unsupported hardware)' }
        elseif ($usb) { 'USB Windows Setup: standard requirements' } else { 'Apply image directly; no USB Setup compatibility check' }
    $digest=Hash-Fields @((Device-Key $d),$layout,$Iso.file.FullName,$fresh.Length,$fresh.LastWriteTimeUtc.Ticks,(Disk-Of $Iso.file.FullName),
        $ix,$edition,$mode,$options.skipTpm,$options.localName,$options.expectedSha256)
    return @{number=[int]$d.Number;key=(Device-Key $d);protected=$protected;model=[string]$d.FriendlyName;
        serial=([string]$d.SerialNumber).Trim();bytes=[uint64]$d.Size;partitions=$part;index=$ix;edition=$edition;mode=$mode;usb=$usb;digest=$digest;
        compatibility=$compatibility;localAccount=$options.localName;isoSha256=$options.expectedSha256;options=$options}
}
function Validate-Approval {
    param($Request,$Plan)
    if ([string]$Request.digest -cne $Plan.digest -or [string]$Request.confirmation -cne ("ERASE DISK "+$Plan.number)) {
        throw 'The confirmation no longer matches the disk, ISO, or edition.'
    }
}
function Assert-Storage {
    param($Request,$Iso)
    $live=Get-DiskImage -ImagePath $Iso.file.FullName
    if (-not $live.Attached) { throw 'The ISO was ejected.' }
    $vol=@($live | Get-Volume | Where-Object { $_.DriveLetter })
    if ($vol.Count -ne 1 -or [string]$vol[0].DriveLetter -ne $Iso.letter) { throw 'The mounted ISO drive changed.' }
    $safe=Read-Plan $Request $Iso
    Validate-Approval $Request $safe
    return $safe
}
function Run-Native {
    param([string]$Tool,[string[]]$NativeArgs,[string]$Label,[int]$Low=-1,[int]$High=-1)
    $prev=-1
    & (Native-Path $Tool) @NativeArgs | ForEach-Object {
        $line=[string]$_
        if ($script:logDir -and $line.Trim()) { Add-Content -LiteralPath (Join-Path $script:logDir 'Native.log') -Value $line }
        if ($Low -ge 0 -and $line -match '(\d{1,3})(?:[.,]\d+)?%') {
            $percent=$Low+[int](([Math]::Min(100,[int]$Matches[1])/100.0)*($High-$Low))
            if ($percent -gt $prev) { $prev=$percent; Emit 'STATUS' @{message=$Label;percent=$percent} }
        }
    }
    if ($LASTEXITCODE -ne 0) { throw "$Label failed (exit code $LASTEXITCODE)." }
}
function Begin-Layout {
    param($Request,$Iso,$Plan)
    $script:currentPlan=Assert-Storage $Request $Iso
    Step 'Preparing the confirmed target. Do not unplug it or shut down.' 12
    $d=Find-Selected $Plan.number $Plan.key $script:currentPlan.protected
    $script:eraseStarted=$true
    if ([string]$d.PartitionStyle -ne 'RAW') { $null=Clear-Disk -InputObject $d -RemoveData -RemoveOEM -Confirm:$false }
    $d=Find-Selected $Plan.number $Plan.key $script:currentPlan.protected
    if ([string]$d.PartitionStyle -ne 'RAW') { throw 'Target did not clear to RAW.' }
    $null=Initialize-Disk -InputObject $d -PartitionStyle GPT -Confirm:$false
    return (Find-Selected $Plan.number $Plan.key $script:currentPlan.protected)
}
function Install-Internal {
    param($Request,$Iso,$Plan)
    $null=Begin-Layout $Request $Iso $Plan
    $Plan=$script:currentPlan
    $n=$Plan.number
    $esp=Ensure-Letter (New-Partition -DiskNumber $n -Size 320MB -GptType $script:efi)
    $script:tempLetters+=$esp
    $e=Volume-Letter $esp $Plan
    $null=Format-Volume -DriveLetter $e[0] -FileSystem FAT32 -NewFileSystemLabel WIN11BOOT -Force -Confirm:$false
    $null=Find-Selected $n $Plan.key $Plan.protected
    $null=New-Partition -DiskNumber $n -Size 16MB -GptType $script:msr
    $null=Find-Selected $n $Plan.key $Plan.protected
    $w=New-Partition -DiskNumber $n -UseMaximumSize -AssignDriveLetter
    $win=Volume-Letter $w $Plan
    $null=Format-Volume -DriveLetter $win[0] -FileSystem NTFS -NewFileSystemLabel Windows11 -Force -Confirm:$false
    $null=Volume-Letter $w $Plan
    $supported=Get-PartitionSupportedSize -DiskNumber $n -PartitionNumber $w.PartitionNumber
    $newSize=[uint64]($w.Size-1536MB)
    if ($newSize -lt $supported.SizeMin -or $newSize -gt $supported.SizeMax) { throw 'Unable to reserve space for Windows Recovery.' }
    $null=Resize-Partition -DiskNumber $n -PartitionNumber $w.PartitionNumber -Size $newSize
    $null=Find-Selected $n $Plan.key $Plan.protected
    $rp=Ensure-Letter (New-Partition -DiskNumber $n -UseMaximumSize -AssignDriveLetter)
    $script:tempLetters+=$rp
    $r=Volume-Letter $rp $Plan
    $null=Format-Volume -DriveLetter $r[0] -FileSystem NTFS -NewFileSystemLabel 'Windows RE' -Force -Confirm:$false

    $win=Volume-Letter $w $Plan
    Step 'Applying Windows. Leave the PC on.' 20
    Run-Native 'dism.exe' @('/Apply-Image',"/ImageFile:$($Iso.payload)","/Index:$($Plan.index)","/ApplyDir:$win\",'/CheckIntegrity','/Verify',('/LogPath:'+(Join-Path $script:logDir 'DISM.log'))) 'Applying Windows' 20 84
    $winDir="$win\Windows"
    if (-not (Test-Path -LiteralPath "$winDir\System32\ntoskrnl.exe" -PathType Leaf)) { throw 'Installed Windows files could not be verified.' }
    if ($Plan.localAccount) {
        $null=Volume-Letter $w $Plan
        $answerPath=Join-Path $winDir 'Panther\unattend.xml'
        Step 'Configuring the optional local account on the new installation.' 86
        Write-NewAnswer (New-Unattend $Plan.options) $answerPath
    }
    Step 'Creating and checking independent UEFI boot files.' 87
    $e=Volume-Letter $esp $Plan
    $null=Volume-Letter $w $Plan
    Run-Native 'bcdboot.exe' @($winDir,'/s',$e,'/f','UEFI') 'Setting up UEFI boot files'
    $store="$e\EFI\Microsoft\Boot\BCD"
    foreach ($f in @($store,"$e\EFI\Boot\bootx64.efi","$e\EFI\Microsoft\Boot\bootmgfw.efi")) {
        if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { throw "Boot file missing: $f" }
    }
    $bcd=@(& (Native-Path 'bcdedit.exe') /store $store /enum '{default}')
    $pat=[regex]::Escape("partition=$win")
    if ($LASTEXITCODE -ne 0 -or @($bcd | Where-Object { $_ -match "(?i)$pat\s*$" }).Count -lt 2) { throw 'New boot configuration did not point to the target Windows partition.' }
    $warning=''
    try {
        Step 'Setting up Windows Recovery on the new drive.' 93
        $r=Volume-Letter $rp $Plan
        $null=New-Item -Path "$r\Recovery\WindowsRE" -ItemType Directory -Force
        Copy-Item -LiteralPath "$winDir\System32\Recovery\Winre.wim" -Destination "$r\Recovery\WindowsRE\Winre.wim" -Force
        Run-Native 'reagentc.exe' @('/setreimage','/path',"$r\Recovery\WindowsRE",'/target',$winDir) 'Setting up offline recovery'
        $null=Volume-Letter $rp $Plan
        $null=Set-Partition -DiskNumber $n -PartitionNumber $rp.PartitionNumber -GptType $script:recovery -NoDefaultDriveLetter $true
    } catch {
        $warning='Windows Recovery was not fully configured. See the setup log.'
        Step $warning
    }
    $next='Finish any remaining Windows setup screens.'
    if ($Plan.localAccount) { $next='Use the new local account and its temporary password when Windows asks you to sign in. Change the password after setup and remove any leftover answer file. Some setup screens can still appear.' }
    return @{message='Prepared for first boot';detail="Restart manually, open the one-time UEFI boot menu and select $($Plan.model). $next Your default boot order was not changed.";warning=$warning;log=$script:logDir}
}
function Get-MediaStage {
    $stage=Join-Path $script:logDir 'MediaStage'
    if (-not (Test-Path -LiteralPath $stage)) { $null=New-Item -Path $stage -ItemType Directory }
    return (Local-Entry $stage -Directory).FullName
}
function Stage-TpmBoot {
    param([string]$Source)
    $stage=Get-MediaStage
    $free=Get-Volume -DriveLetter ([char]$stage[0])
    if ([uint64]$free.SizeRemaining -lt 5GB) { throw 'At least 5 GB of temporary disk space is needed for the TPM option.' }
    $wim=Join-Path $stage 'boot.wim'
    $mount=Join-Path $stage 'WinPE'
    $null=New-Item -Path $mount -ItemType Directory
    Copy-Item -LiteralPath $Source -Destination $wim
    (Get-Item -LiteralPath $wim -Force).IsReadOnly=$false
    $hive='DriveSetupPE_'+[Guid]::NewGuid().ToString('N')
    $hiveRoot='HKLM\'+$hive
    $mounted=$false; $loaded=$false
    try {
        $image=Get-WindowsImage -ImagePath $wim -Index 2
        if ([int]$image.ImageIndex -ne 2 -or [string]$image.Architecture -notin @('9','AMD64','x64')) { throw 'Could not verify the x64 Windows Setup image.' }
        Run-Native 'dism.exe' @('/Mount-Image',"/ImageFile:$wim",'/Index:2',"/MountDir:$mount",'/CheckIntegrity') 'Opening the temporary Windows Setup image'
        $mounted=$true
        $system=Join-Path $mount 'Windows\System32\config\SYSTEM'
        $null=Local-File $system
        Run-Native 'reg.exe' @('load',$hiveRoot,$system) 'Loading the temporary Setup registry'
        $loaded=$true
        $key=$hiveRoot+'\Setup\LabConfig'
        Run-Native 'reg.exe' @('add',$key,'/v','BypassTPMCheck','/t','REG_DWORD','/d','1','/f') 'Setting the USB installer TPM option'
        $check=@(& (Native-Path 'reg.exe') query $key /v BypassTPMCheck)
        if ($LASTEXITCODE -ne 0 -or ($check -join ' ') -notmatch 'BypassTPMCheck\s+REG_DWORD\s+0x1\b') { throw 'The temporary Windows Setup registry option did not verify.' }
        Run-Native 'reg.exe' @('unload',$hiveRoot) 'Closing the temporary Setup registry'
        $loaded=$false
        Run-Native 'dism.exe' @('/Unmount-Image',"/MountDir:$mount",'/Commit','/CheckIntegrity') 'Saving the temporary Windows Setup image'
        $mounted=$false
        $new=Get-Item -LiteralPath $wim
        $null=Get-WindowsImage -ImagePath $wim -Index 2
        if ($new.Length -gt 4294967295) { throw 'The modified Setup image is too large for a FAT32 USB.' }
        return $new
    } finally {
        if ($loaded) {
            try { Run-Native 'reg.exe' @('unload',$hiveRoot) 'Closing the temporary Setup registry'; $loaded=$false }
            catch { $script:keepStage=$true; Step 'Temporary Setup registry cleanup could not be verified.' }
        }
        if ($mounted -and -not $loaded) {
            try { Run-Native 'dism.exe' @('/Unmount-Image',"/MountDir:$mount",'/Discard') 'Discarding the temporary image changes' }
            catch { $script:keepStage=$true; Step 'Temporary image cleanup could not be verified.' }
        }
    }
}
function Stage-UsbImage {
    param($Iso,$Plan)
    $fatMax=4294967295
    $src=Get-Item -LiteralPath $Iso.payload
    if ($Plan.index -eq 0 -and $src.Length -le $fatMax) { return $src }
    $stage=Get-MediaStage
    $stageVol=Get-Volume -DriveLetter ([char]$stage[0])
    if ([uint64]$stageVol.SizeRemaining -lt [uint64][Math]::Max(8GB,($src.Length*2+2GB))) { throw 'Insufficient free space on the current drive to prepare the USB image safely.' }
    $toSplit=$src.FullName
    if ($Plan.index -ne 0 -or $src.Extension -ieq '.esd') {
        $chosen=@($Plan.index)
        if ($Plan.index -eq 0) { $chosen=@($Iso.images.ImageIndex) }
        $toSplit=Join-Path $stage 'install.wim'
        foreach ($ix in $chosen) {
            Run-Native 'dism.exe' @('/Export-Image',"/SourceImageFile:$($src.FullName)","/SourceIndex:$ix","/DestinationImageFile:$toSplit",'/Compress:max','/CheckIntegrity') 'Preparing the Windows edition'
        }
    }
    $new=Get-Item -LiteralPath $toSplit
    if ($new.Length -le $fatMax) { return $new }
    Run-Native 'dism.exe' @('/Split-Image',"/ImageFile:$toSplit",('/SWMFile:'+(Join-Path $stage 'install.swm')),'/FileSize:3800','/CheckIntegrity') 'Splitting the install image for FAT32'
    $parts=@(Get-ChildItem -LiteralPath $stage -Filter 'install*.swm' -File | Sort-Object Name)
    if (-not $parts.Count -or -not (Test-Path -LiteralPath (Join-Path $stage 'install.swm') -PathType Leaf) -or
        @($parts | Where-Object { $_.Length -gt $fatMax }).Count) { throw 'The install image could not be split for FAT32.' }
    return $parts
}
function Create-Usb {
    param($Request,$Iso,$Plan)
    foreach ($p in @('efi\boot\bootx64.efi','sources\boot.wim','setup.exe')) {
        if (-not (Test-Path -LiteralPath (Join-Path $Iso.root $p) -PathType Leaf)) { throw "ISO is missing Windows Setup file: $p" }
    }
    Step 'Preparing Windows Setup files. The USB has not been erased.'
    $files=@(Get-ChildItem -LiteralPath $Iso.root -Recurse -Force -File | Where-Object { $_.FullName -ine $Iso.payload })
    if (@($files | Where-Object { $_.Length -gt 4294967295 }).Count) { throw 'A Setup file exceeds the FAT32 size limit.' }
    $images=@(Stage-UsbImage $Iso $Plan)
    $boot=$null
    if ($Plan.options.skipTpm) {
        $boot=Stage-TpmBoot (Join-Path $Iso.root 'sources\boot.wim')
        $files=@($files | Where-Object { $_.FullName -ine (Join-Path $Iso.root 'sources\boot.wim') })+@($boot)
    }
    $answer=New-Unattend $Plan.options
    $bytes=[uint64](($files | Measure-Object Length -Sum).Sum + ($images | Measure-Object Length -Sum).Sum)
    $usable=[Math]::Min(30GB,($Plan.bytes-32MB))
    if ($bytes+128MB -gt $usable) { throw 'The USB is too small for the prepared installation media.' }
    $disk=Begin-Layout $Request $Iso $Plan
    $Plan=$script:currentPlan
    $size=[uint64]([Math]::Floor([Math]::Min(30GB,($disk.LargestFreeExtent-8MB))/1MB)*1MB)
    $esp=Ensure-Letter (New-Partition -DiskNumber $Plan.number -Size $size -GptType $script:efi)
    $drive=Volume-Letter $esp $Plan
    $null=Format-Volume -DriveLetter $drive[0] -FileSystem FAT32 -NewFileSystemLabel WIN11_SETUP -Force -Confirm:$false
    $copied=[uint64]0
    $last=14
    foreach ($f in ($files+$images)) {
        $drive=Volume-Letter $esp $Plan
        if ($f.FullName.StartsWith($Iso.root,[StringComparison]::OrdinalIgnoreCase)) { $rel=$f.FullName.Substring($Iso.root.Length) }
        else { $rel='sources\'+$f.Name }
        $dest=Join-Path "$drive\" $rel
        $dir=[IO.Path]::GetDirectoryName($dest)
        if (-not (Test-Path -LiteralPath $dir -PathType Container)) { $null=New-Item -Path $dir -ItemType Directory -Force }
        Copy-Item -LiteralPath $f.FullName -Destination $dest -Force
        if ((Get-Item -LiteralPath $dest -Force).Length -ne $f.Length) { throw "Copied file did not match expected size: $rel" }
        $copied += [uint64]$f.Length
        $pct=15+[int](79*$copied/[double]$bytes)
        if ($pct -gt $last) { $last=$pct; Emit 'STATUS' @{message='Copying and checking Windows Setup files';percent=$pct} }
    }
    Step 'Verifying the USB boot and installation files.' 96
    $drive=Volume-Letter $esp $Plan
    if ($null -ne $answer) {
        $null=Volume-Letter $esp $Plan
        Write-NewAnswer $answer (Join-Path "$drive\" 'autounattend.xml')
    }
    foreach ($f in @('efi\boot\bootx64.efi','sources\boot.wim')+@($images | ForEach-Object {'sources\'+$_.Name})) {
        if (-not (Test-Path -LiteralPath (Join-Path "$drive\" $f) -PathType Leaf)) { throw "USB verification failed: $f" }
    }
    $details='Eject safely and boot from this USB in the one-time UEFI menu. Windows Setup still asks which disk to install to. The USB is not a portable Windows desktop.'
    $warning=''
    if ($Plan.options.skipTpm) { $warning='The TPM option is for clean Setup from this USB. Microsoft does not guarantee support or updates on unsupported hardware.' }
    if ($Plan.localAccount) { $details += ' Use the temporary password at Windows sign-in. After setup, remove autounattend.xml from the USB and change that password. Do not share the prepared USB.' }
    return @{message='Windows Setup USB prepared';detail=$details;warning=$warning;log=$script:logDir}
}
function Invoke-Request {
    param($r)
    if ($env:PROCESSOR_ARCHITECTURE -ne 'AMD64' -or [Environment]::OSVersion.Version.Build -lt 22000) { throw 'Run Drive Setup from an existing x64 Windows 11 desktop.' }
    $p=([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Windows did not grant administrator permission.' }
    Import-Module Storage,Dism
    if ($r.action -eq 'devices') {
        $isoPath=''
        if ([string]$r.iso) { $isoPath=(Local-File $r.iso).FullName }
        $protect=@(Protected-Disks (Local-File $r.appPath).FullName $isoPath)
        $d=@(Get-Disk | Sort-Object Number)
        return @{devices=@($d | ForEach-Object {
            @{number=[int]$_.Number;title=[string]$_.FriendlyName;bytes=[uint64]$_.Size;bus=[string]$_.BusType;serial=([string]$_.SerialNumber).Trim();
                key=(Device-Key $_);blocked=(Block-Reason $_ $d $protect)}
        })}
    }
    if ($r.action -notin @('inspect','plan','run')) { throw 'Unknown request.' }
    Step 'Reading the Windows ISO. No disk has been erased.'
    $iso=Open-Iso $r.iso
    if ($r.action -eq 'inspect') { return @{version=$iso.version;editions=@($iso.images | ForEach-Object {@{index=[int]$_.ImageIndex;name=[string]$_.ImageName}})} }
    $plan=Read-Plan $r $iso
    if ($r.action -eq 'plan') {
        return @{number=$plan.number;model=$plan.model;serial=$plan.serial;bytes=$plan.bytes;partitions=$plan.partitions;
            edition=$plan.edition;mode=$plan.mode;digest=$plan.digest;usb=$plan.usb;compatibility=$plan.compatibility;
            localAccount=$plan.localAccount;isoSha256=$plan.isoSha256}
    }
    Validate-Approval $r $plan
    if (-not $plan.usb) {
        Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class DriveSetupFirmware {
    [DllImport("kernel32.dll", SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetFirmwareType(out uint firmwareType);
}
'@
        [uint32]$firmware=0
        if (-not [DriveSetupFirmware]::GetFirmwareType([ref]$firmware) -or $firmware -ne 2) { throw 'Internal installation requires the PC to be booted in UEFI mode.' }
    }
    $logRoot=Join-Path $env:LOCALAPPDATA 'Drive Setup\Logs'
    $script:logDir=Join-Path $logRoot ((Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+[Guid]::NewGuid().ToString('N').Substring(0,8))
    $null=New-Item -Path $script:logDir -ItemType Directory -Force
    Step ("{0} | Disk {1} {2} | {3}" -f $plan.mode,$plan.number,$plan.model,$plan.edition) 3
    if ($plan.usb) { return (Create-Usb $r $iso $plan) }
    return (Install-Internal $r $iso $plan)
}
$result=$null
$failure=$null
try {
    $line=[Console]::ReadLine()
    if (-not $line) { throw 'No request received.' }
    $json=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($line))
    $result=Invoke-Request (ConvertFrom-Json -InputObject $json)
} catch {
    $failure=$_.Exception.Message
    if ($script:eraseStarted) { $failure += ' The selected disk may be partially prepared. Read the log before retrying.' }
    else { $failure += ' No target partitions were erased.' }
} finally {
    foreach ($t in $script:tempLetters) {
        try {
            $part=Get-Partition -DiskNumber $t.DiskNumber -PartitionNumber $t.PartitionNumber
            if ([string]$part.DriveLetter -match '^[A-Za-z]$') {
                $l=Volume-Letter $t $script:currentPlan
                $null=Remove-PartitionAccessPath -DiskNumber $t.DiskNumber -PartitionNumber $t.PartitionNumber -AccessPath "$l\"
            }
        } catch { Emit 'STATUS' @{message='A temporary volume letter could not be removed.';percent=-1} }
    }
    if ($script:mountedByUs) {
        try { $null=Dismount-DiskImage -ImagePath $script:mountedByUs }
        catch { Emit 'STATUS' @{message='Eject the ISO in File Explorer if it is still mounted.';percent=-1} }
    }
    if ($script:logDir) {
        $stage=Join-Path $script:logDir 'MediaStage'
        if ((Test-Path -LiteralPath $stage -PathType Container) -and -not $script:keepStage) {
            try {
                $root=(Local-Entry $script:logDir -Directory).FullName
                $resolved=(Local-Entry $stage -Directory).FullName
                if ($resolved -cne (Join-Path $root 'MediaStage')) { throw 'Unverified staging path.' }
                $reparse=@(Get-ChildItem -LiteralPath $resolved -Force -Recurse -ErrorAction Stop | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint })
                if ($reparse.Count) { throw 'Staging directory contains a reparse point.' }
                Remove-Item -LiteralPath $resolved -Recurse -Force
            } catch { Emit 'STATUS' @{message='Temporary image files remain in the log folder.';percent=-1} }
        }
        if ($failure) { Add-Content -LiteralPath (Join-Path $script:logDir 'Setup.log') -Value $failure }
    }
}
if ($failure) { Emit 'ERROR' @{message=$failure;log=$script:logDir}; exit 1 }
Emit 'RESULT' $result
exit 0

