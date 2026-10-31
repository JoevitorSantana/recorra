# reorganizar-estrutura.ps1
# Reorganiza o repositorio Recorra para a estrutura da apostila (Parte 0, secao 0.5.2).
#
# ANTES DE RODAR: feche o Visual Studio.
# COMO RODAR (na pasta C:\Users\Joevitor\Projects\recorra):
#   powershell -ExecutionPolicy Bypass -File .\reorganizar-estrutura.ps1
#
# O que o script faz:
#   1. Apaga bin/, obj/ e .vs/ (arquivos gerados, recriados no build)
#   2. Cria um backup .zip da pasta Recorra atual
#   3. Move cada projeto para building-blocks\src|tests e services\subscriptions\src|tests
#   4. Sobe global.json e Directory.*.props para a raiz do repositorio (onde esta o .git)
#   5. Corrige os caminhos de todas as <ProjectReference>
#   6. Recria a solucao com pastas de solucao espelhando as pastas fisicas
#   7. Cria o .gitignore (se nao existir), compila e roda os testes

$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
$old  = Join-Path $repo 'Recorra'

$destinos = [ordered]@{
    'Recorra.BuildingBlocks.Domain'          = 'building-blocks\src'
    'Recorra.BuildingBlocks.UnitTests'       = 'building-blocks\tests'
    'Recorra.Subscriptions.Domain'           = 'services\subscriptions\src'
    'Recorra.Subscriptions.Application'      = 'services\subscriptions\src'
    'Recorra.Subscriptions.Infra.Data'       = 'services\subscriptions\src'
    'Recorra.Subscriptions.Infra.Messaging'  = 'services\subscriptions\src'
    'Recorra.Subscriptions.Api'              = 'services\subscriptions\src'
    'Recorra.Subscriptions.UnitTests'        = 'services\subscriptions\tests'
    'Recorra.Subscriptions.IntegrationTests' = 'services\subscriptions\tests'
    'Recorra.Subscriptions.EndToEndTests'    = 'services\subscriptions\tests'
}

function Write-Step($texto) { Write-Host "`n==> $texto" -ForegroundColor Cyan }

# ---------------------------------------------------------------------------
Write-Step 'Verificando pre-condicoes'
if (-not (Test-Path $old)) { throw "Pasta '$old' nao encontrada. Rode o script em C:\Users\Joevitor\Projects\recorra." }
if (Get-Process devenv -ErrorAction SilentlyContinue) { throw 'O Visual Studio esta aberto. Feche-o e rode o script de novo.' }
foreach ($p in $destinos.Keys) {
    if (-not (Test-Path (Join-Path $old $p))) { throw "Projeto '$p' nao encontrado em '$old'." }
    if (Test-Path (Join-Path $repo (Join-Path $destinos[$p] $p))) { throw "Destino de '$p' ja existe. O script ja foi executado?" }
}

# ---------------------------------------------------------------------------
Write-Step 'Apagando bin/, obj/ e .vs/'
Get-ChildItem $old -Directory -Recurse -Force |
    Where-Object { $_.Name -in 'bin', 'obj' } |
    Sort-Object { $_.FullName.Length } -Descending |
    ForEach-Object { Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
Remove-Item (Join-Path $old '.vs')  -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $repo '.vs') -Recurse -Force -ErrorAction SilentlyContinue

# ---------------------------------------------------------------------------
$backup = Join-Path (Split-Path $repo -Parent) ("recorra-backup-{0:yyyyMMdd-HHmmss}.zip" -f (Get-Date))
Write-Step "Criando backup em $backup"
Compress-Archive -Path $old -DestinationPath $backup

# ---------------------------------------------------------------------------
Write-Step 'Movendo projetos'
$caminhos = @{}
foreach ($p in $destinos.Keys) {
    $pastaDestino = Join-Path $repo $destinos[$p]
    New-Item -ItemType Directory -Force -Path $pastaDestino | Out-Null
    Move-Item (Join-Path $old $p) (Join-Path $pastaDestino $p)
    $caminhos[$p] = Join-Path $pastaDestino "$p\$p.csproj"
    Write-Host "  $p -> $($destinos[$p])"
}

# ---------------------------------------------------------------------------
Write-Step 'Movendo arquivos de configuracao para a raiz do repositorio'
foreach ($arquivo in 'global.json', 'Directory.Build.props', 'Directory.Packages.props', '.editorconfig', '.gitignore') {
    $origem = Join-Path $old $arquivo
    if (Test-Path $origem) {
        if (Test-Path (Join-Path $repo $arquivo)) {
            Write-Warning "$arquivo ja existe na raiz; mantendo o da raiz e deixando o antigo em $old"
        } else {
            Move-Item $origem $repo
            Write-Host "  $arquivo"
        }
    }
}
# A solucao antiga sera recriada do zero
Get-ChildItem $old -File -Filter 'Recorra.sln*' | Remove-Item -Force

# ---------------------------------------------------------------------------
Write-Step 'Corrigindo ProjectReference'
function Get-RelativePath([string]$deArquivo, [string]$paraArquivo) {
    $de   = New-Object System.Uri(((Split-Path $deArquivo -Parent).TrimEnd('\') + '\'))
    $para = New-Object System.Uri($paraArquivo)
    [System.Uri]::UnescapeDataString($de.MakeRelativeUri($para).ToString()).Replace('/', '\')
}

$utf8ComBom = New-Object System.Text.UTF8Encoding($true)
foreach ($p in $destinos.Keys) {
    $csproj = $caminhos[$p]
    $conteudo = [System.IO.File]::ReadAllText($csproj)
    $novo = [regex]::Replace($conteudo, '<ProjectReference Include="([^"]+)"', {
        param($m)
        $nome = [System.IO.Path]::GetFileNameWithoutExtension($m.Groups[1].Value)
        if (-not $caminhos.ContainsKey($nome)) { return $m.Value }
        '<ProjectReference Include="' + (Get-RelativePath $csproj $caminhos[$nome]) + '"'
    })
    if ($novo -ne $conteudo) {
        [System.IO.File]::WriteAllText($csproj, $novo, $utf8ComBom)
        Write-Host "  $p.csproj atualizado"
    }
}

# ---------------------------------------------------------------------------
Write-Step 'Recriando a solucao'
Set-Location $repo
dotnet new sln -n Recorra
if ($LASTEXITCODE -ne 0) { throw 'Falha ao criar a solucao.' }
$sln = Get-ChildItem $repo -File | Where-Object { $_.Name -match '^Recorra\.slnx?$' } | Select-Object -First 1
foreach ($p in $destinos.Keys) {
    # Sem --solution-folder, o dotnet cria pastas de solucao iguais as pastas fisicas
    dotnet sln $sln.Name add $caminhos[$p]
    if ($LASTEXITCODE -ne 0) { throw "Falha ao adicionar $p na solucao." }
}

# ---------------------------------------------------------------------------
if (-not (Test-Path (Join-Path $repo '.gitignore'))) {
    Write-Step 'Criando .gitignore'
    dotnet new gitignore
}

# ---------------------------------------------------------------------------
Write-Step 'Conferindo sobras na pasta antiga'
$sobras = Get-ChildItem $old -Force -Recurse -ErrorAction SilentlyContinue
if (-not $sobras) {
    Remove-Item $old -Force
    Write-Host '  Pasta Recorra antiga vazia: removida.'
} else {
    Write-Warning "Ainda ha arquivos em $old (nao foram apagados):"
    $sobras | ForEach-Object { Write-Host "    $($_.FullName)" }
}

# ---------------------------------------------------------------------------
Write-Step 'Compilando e testando'
dotnet build
if ($LASTEXITCODE -ne 0) { throw 'Build falhou. Veja os erros acima.' }
dotnet test --no-build

Write-Step 'Estrutura final'
Get-ChildItem $repo -Recurse -Filter *.csproj | Select-Object -ExpandProperty FullName
Write-Host "`nPronto! Abra $($sln.FullName) no Visual Studio." -ForegroundColor Green
Write-Host "Backup da estrutura antiga: $backup" -ForegroundColor Green
