# DevApps: manage apps in apps.json, detect projects, run and open them
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$file = Join-Path $PSScriptRoot 'apps.json'
$script:apps = @()
$script:projects = @()
$script:canSave = $true
$envNames = 'dev', 'qa', 'prod'

function Msg($text) { [void][System.Windows.Forms.MessageBox]::Show($text, 'DevApps') }

function Add-Control($parent, $type, $x, $y, $w, $h, $text) {
    $c = New-Object "System.Windows.Forms.$type"
    $c.SetBounds($x, $y, $w, $h)
    if ($text) { $c.Text = $text }
    $parent.Controls.Add($c)
    $c
}

function New-Window($title, $w, $h) {
    $f = New-Object System.Windows.Forms.Form
    $f.Text = $title
    $f.ClientSize = New-Object System.Drawing.Size($w, $h)
    $f.FormBorderStyle = 'FixedDialog'
    $f.MaximizeBox = $false
    $f.StartPosition = 'CenterScreen'
    $f
}

# Look for solutions, web projects and package.json (3 levels deep)
function Find-Projects($folder, $repo, $depth = 0) {
    if (-not $folder -or -not (Test-Path -LiteralPath $folder)) { return }
    foreach ($i in Get-ChildItem -LiteralPath $folder -ErrorAction SilentlyContinue) {
        if ($i.PSIsContainer) {
            if ($depth -lt 3 -and $i.Name -notmatch '^(node_modules|bin|obj|dist|packages|\..*)$') {
                Find-Projects $i.FullName $repo ($depth + 1)
            }
            continue
        }
        $type = $null; $cmd = $null
        if ($i.Extension -in '.sln', '.slnx') { $type = 'Solution' }
        elseif ($i.Extension -eq '.csproj') {
            $xml = Get-Content -LiteralPath $i.FullName -Raw
            if ($xml -match 'Microsoft\.NET\.Sdk\.Web') {
                $type = 'ASP.NET Core'
                if (Test-Path -LiteralPath (Join-Path $i.DirectoryName 'Views')) { $type = 'ASP.NET Core MVC' }
                $cmd = "dotnet run --project `"$($i.Name)`""
            }
            elseif ($xml -match 'System\.Web\.Mvc|Microsoft\.AspNet\.Mvc') { $type = 'MVC (.NET Framework)' }
        }
        elseif ($i.Name -eq 'package.json') {
            try { $scripts = (Get-Content -LiteralPath $i.FullName -Raw | ConvertFrom-Json).scripts } catch { $scripts = $null }
            $type = 'package.json'
            if ($scripts.start) { $cmd = 'npm start' } elseif ($scripts.dev) { $cmd = 'npm run dev' }
        }
        if ($type) {
            [pscustomobject]@{ Label = "$repo | $type | $($i.Name)"; Type = $type; Path = $i.FullName; Dir = $i.DirectoryName; Cmd = $cmd }
        }
    }
}

function Get-Selected { $script:apps | Where-Object { $_.name -eq $list.SelectedItem } | Select-Object -First 1 }

function Show-Details {
    $grid.Rows.Clear()
    $envName = [string]$envBox.SelectedItem
    $banner.Text = if ($envName -eq 'prod') { 'PRODUCTION - be careful' } else { '' }
    $app = Get-Selected
    if (-not $app) { return }
    foreach ($r in $app.repos.PSObject.Properties) { [void]$grid.Rows.Add("$($r.Name) folder", $r.Value) }
    if ($app.environments.$envName) {
        foreach ($p in $app.environments.$envName.PSObject.Properties) { [void]$grid.Rows.Add($p.Name, $p.Value) }
    }
}

function Show-Projects {
    $projBox.Items.Clear()
    $app = Get-Selected
    $script:projects = @(if ($app) { foreach ($r in $app.repos.PSObject.Properties) { Find-Projects $r.Value $r.Name } })
    foreach ($p in $script:projects) { [void]$projBox.Items.Add($p.Label) }
    if ($projBox.Items.Count) { $projBox.SelectedIndex = 0 }
}

function Update-List($select) {
    $list.Items.Clear()
    foreach ($a in $script:apps) {
        if (([string]$a.name).ToLower().Contains($search.Text.ToLower())) { [void]$list.Items.Add($a.name) }
    }
    if ($select -and $list.Items.Contains($select)) { $list.SelectedItem = $select }
    elseif ($list.Items.Count) { $list.SelectedIndex = 0 }
    else { Show-Details; Show-Projects }
}

function Import-Apps {
    $script:apps = @(); $script:canSave = $true
    if (Test-Path -LiteralPath $file) {
        try {
            $data = Get-Content -LiteralPath $file -Raw -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
            $script:apps = @($data.apps | Where-Object { $_ })
        } catch {
            $script:canSave = $false
            Msg "Could not read apps.json. Fix it, then Reload.`n$($_.Exception.Message)"
        }
    }
    Update-List
}

function Save-Apps {
    if (Test-Path -LiteralPath $file) { Copy-Item -LiteralPath $file "$file.bak" -Force }
    @{ apps = @($script:apps) } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $file -Encoding UTF8
}

# Add (no argument) or edit an app
function Edit-App($app) {
    if (-not $script:canSave) { Msg 'Fix apps.json and Reload first.'; return }
    $dlg = New-Window $(if ($app) { 'Edit app' } else { 'Add app' }) 700 390
    [void](Add-Control $dlg Label 10 14 90 20 'App name')
    $name = Add-Control $dlg TextBox 100 10 500 24 $app.name
    $boxes = @{}; $y = 45
    foreach ($key in 'frontend', 'backend') {
        [void](Add-Control $dlg Label 10 ($y + 4) 90 20 "$key folder")
        $boxes[$key] = Add-Control $dlg TextBox 100 $y 500 24 $app.repos.$key
        $browse = Add-Control $dlg Button 610 ($y - 1) 80 26 'Browse'
        $browse.Tag = $boxes[$key]
        $browse.Add_Click({
            $pick = New-Object System.Windows.Forms.FolderBrowserDialog
            if ($pick.ShowDialog() -eq 'OK') { $this.Tag.Text = $pick.SelectedPath }
        })
        $y += 35
    }
    $g = Add-Control $dlg DataGridView 10 120 680 220
    $g.RowHeadersWidth = 25
    $g.AutoSizeColumnsMode = 'Fill'
    $g.ColumnCount = 4
    $col = 0
    foreach ($h in @('field') + $envNames) { $g.Columns[$col].Name = $h; $col++ }
    $fields = @('url', 'iisServer', 'sqlServer', 'database')
    foreach ($e in $envNames) {
        if ($app.environments.$e) { $fields += $app.environments.$e.PSObject.Properties.Name }
    }
    foreach ($f in $fields | Select-Object -Unique) {
        [void]$g.Rows.Add($f, $app.environments.dev.$f, $app.environments.qa.$f, $app.environments.prod.$f)
    }
    $save = Add-Control $dlg Button 500 350 90 30 'Save'
    $cancel = Add-Control $dlg Button 600 350 90 30 'Cancel'
    $cancel.DialogResult = 'Cancel'
    $save.Add_Click({
        [void]$g.EndEdit()
        $new = $name.Text.Trim()
        if (-not $new) { Msg 'Enter an app name.'; return }
        if ($script:apps | Where-Object { $_.name -eq $new -and $_ -ne $app }) { Msg 'That name already exists.'; return }
        $dlg.DialogResult = 'OK'
    })
    if ($dlg.ShowDialog() -ne 'OK') { return }

    $repos = [ordered]@{}
    if ($app.repos) { foreach ($p in $app.repos.PSObject.Properties) { $repos[$p.Name] = $p.Value } }
    foreach ($key in 'frontend', 'backend') {
        $path = $boxes[$key].Text.Trim().Trim('"')
        if ($path) { $repos[$key] = $path } else { $repos.Remove($key) }
    }
    $envs = [ordered]@{}
    foreach ($n in 1..3) {
        $values = [ordered]@{}
        foreach ($row in $g.Rows) {
            $f = ([string]$row.Cells[0].Value).Trim()
            $v = ([string]$row.Cells[$n].Value).Trim()
            if ($f -and $v) { $values[$f] = $v }
        }
        $envs[$envNames[$n - 1]] = [pscustomobject]$values
    }
    $target = if ($app) { $app } else { [pscustomobject]@{} }
    $target | Add-Member name $name.Text.Trim() -Force
    $target | Add-Member repos ([pscustomobject]$repos) -Force
    $target | Add-Member environments ([pscustomobject]$envs) -Force
    if (-not $app) { $script:apps = @($script:apps) + $target }
    Save-Apps
    $search.Text = ''
    Update-List $target.name
}

function Get-Project { if ($projBox.SelectedIndex -ge 0) { $script:projects[$projBox.SelectedIndex] } }

$form = New-Window 'DevApps' 800 500
$search = Add-Control $form TextBox 10 10 220 24
$list = Add-Control $form ListBox 10 40 220 410
$btnAdd = Add-Control $form Button 10 460 70 30 'Add'
$btnEdit = Add-Control $form Button 85 460 70 30 'Edit'
$btnDel = Add-Control $form Button 160 460 70 30 'Delete'
$envBox = Add-Control $form ComboBox 240 10 100 24
$envBox.DropDownStyle = 'DropDownList'
[void]$envBox.Items.AddRange($envNames)
$banner = Add-Control $form Label 350 13 440 22
$banner.ForeColor = [System.Drawing.Color]::Firebrick
$grid = Add-Control $form DataGridView 240 40 550 340
$grid.ReadOnly = $true
$grid.AllowUserToAddRows = $false
$grid.RowHeadersVisible = $false
$grid.AutoSizeColumnsMode = 'Fill'
$grid.ColumnCount = 2
$grid.Columns[0].Name = 'Item'
$grid.Columns[0].FillWeight = 30
$grid.Columns[1].Name = 'Value'
$grid.Columns[1].FillWeight = 70
[void](Add-Control $form Label 240 394 100 20 'Project found')
$projBox = Add-Control $form ComboBox 345 390 445 24
$projBox.DropDownStyle = 'DropDownList'
$btnRun = Add-Control $form Button 240 425 80 30 'Run'
$btnVS = Add-Control $form Button 330 425 140 30 'Visual Studio'
$btnCode = Add-Control $form Button 480 425 100 30 'VS Code'
$btnUrl = Add-Control $form Button 590 425 100 30 'Open URL'
$btnReload = Add-Control $form Button 700 425 90 30 'Reload'

$search.Add_TextChanged({ Update-List })
$list.Add_SelectedIndexChanged({ Show-Details; Show-Projects })
$envBox.Add_SelectedIndexChanged({ Show-Details })
$btnReload.Add_Click({ Import-Apps })
$btnAdd.Add_Click({ Edit-App $null })
$btnEdit.Add_Click({ $a = Get-Selected; if ($a) { Edit-App $a } })

$btnDel.Add_Click({
    $a = Get-Selected
    if (-not $a -or -not $script:canSave) { return }
    if ([System.Windows.Forms.MessageBox]::Show("Delete '$($a.name)' from the list?", 'DevApps', 'YesNo') -ne 'Yes') { return }
    $script:apps = @($script:apps | Where-Object { $_ -ne $a })
    Save-Apps
    Update-List
})

$btnRun.Add_Click({
    $p = Get-Project
    if (-not $p) { Msg 'No project found. Check the folder paths.' }
    elseif ($p.Cmd) { Start-Process cmd.exe -ArgumentList '/k', $p.Cmd -WorkingDirectory $p.Dir }
    elseif ($p.Type -eq 'MVC (.NET Framework)') { Msg 'Open it in Visual Studio and press F5.' }
    else { Msg 'Pick a web project, or a package.json with a start or dev script.' }
})

$btnVS.Add_Click({
    $p = Get-Project
    if (-not $p -or $p.Type -eq 'package.json') { $p = $script:projects | Where-Object Type -eq 'Solution' | Select-Object -First 1 }
    if (-not $p) { Msg 'No solution or .NET web project found.'; return }
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $devenv = if (Test-Path $vswhere) { & $vswhere -latest -property productPath | Select-Object -First 1 }
    if ($devenv) { Start-Process $devenv -ArgumentList "`"$($p.Path)`"" }
    else { Invoke-Item -LiteralPath $p.Path }
})

$btnCode.Add_Click({
    $a = Get-Selected
    if (-not $a) { return }
    $paths = @($a.repos.PSObject.Properties.Value | Where-Object { $_ -and (Test-Path -LiteralPath $_) })
    if (-not $paths) { Msg 'No repo folder found. Check the paths.'; return }
    if (-not (Get-Command code -ErrorAction SilentlyContinue)) { Msg 'VS Code "code" command not found in PATH.'; return }
    Start-Process code -ArgumentList ($paths | ForEach-Object { "`"$_`"" }) -WindowStyle Hidden
})

$btnUrl.Add_Click({
    $a = Get-Selected
    $url = $a.environments.([string]$envBox.SelectedItem).url
    if ($url -match '^https?://') { Start-Process $url } else { Msg 'No valid URL for this environment.' }
})

$envBox.SelectedIndex = 0
Import-Apps
[void]$form.ShowDialog()