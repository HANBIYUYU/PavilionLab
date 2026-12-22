param(
    [string]$Models = (Join-Path $PSScriptRoot '..\Models'),
    [string]$Python = 'python',
    [int]$Port = 8765,
    [string]$ClipModel = 'clip-vit-base-patch16',
    [string]$LlmModel = 'Qwen2.5-0.5B-Instruct',
    [string]$LogFile = (Join-Path $PSScriptRoot '..\Logs\semantic-service.log')
)
$ErrorActionPreference = 'Stop'
$serve = Join-Path $PSScriptRoot 'SemanticService\serve.py'
if (-not (Test-Path $serve)) { throw "Missing $serve" }
if (-not (Test-Path (Join-Path $Models $ClipModel))) { throw "Missing clip model under $Models. Run Tools\SemanticService\download_models.py first." }
if (-not (Test-Path (Join-Path $Models $LlmModel))) { throw "Missing Qwen model under $Models. Run Tools\SemanticService\download_models.py first." }
Write-Host "Starting Pavilion Lab semantic service on http://127.0.0.1:$Port (Ctrl+C to stop)"
& $Python $serve --models $Models --clip-model $ClipModel --llm-model $LlmModel --port $Port --log-file $LogFile
exit $LASTEXITCODE
