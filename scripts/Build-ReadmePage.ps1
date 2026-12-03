#requires -Version 7.2
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../.artifacts/readme-page')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$revision = git -C $root rev-parse HEAD
if ($LASTEXITCODE) { throw 'Cannot determine the source revision.' }
$repo = if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { 'Peaker04/IPCManagement' }

function Get-ReadmeBody([string]$filename) {
    $markdown = Get-Content -LiteralPath (Join-Path $root $filename) -Raw -Encoding utf8
    # The page supplies the shared title and language controls.
    $body = $markdown -replace '(?s)\A# IPCManagement\r?\n\s*[^\r\n]*English[^\r\n]*Tiếng Việt[^\r\n]*\r?\n', ''
    if ($body -eq $markdown) { throw "Unexpected title or language navigation in $filename." }
    $html = (ConvertFrom-Markdown -InputObject $body).Html
    [regex]::Replace($html, 'href="(?![a-zA-Z][\w+.-]*:|#|/)([^"]+)"', {
        param($match)
        $target = $match.Groups[1].Value
        $item = Get-Item -LiteralPath (Join-Path $root ($target.Split('#')[0]))
        $route = if ($item.PSIsContainer) { 'tree' } else { 'blob' }
        "href=`"https://github.com/$repo/$route/$revision/$target`""
    })
}

$english = Get-ReadmeBody 'README.md'
$vietnamese = Get-ReadmeBody 'README.vi.md'
$page = @"
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>IPCManagement</title>
</head>
<body>
  <main>
    <h1>IPCManagement</h1>
    <nav aria-label="English / Tiếng Việt">
      <label lang="en"><input type="radio" name="language" value="en" checked> English</label>
      <label lang="vi"><input type="radio" name="language" value="vi"> Tiếng Việt</label>
    </nav>
    <article lang="en">$english</article>
    <article lang="vi" hidden>$vietnamese</article>
  </main>
  <script>
    const choices = document.querySelectorAll('input[name=language]');
    for (const choice of choices) {
      choice.addEventListener('change', () => {
        const language = choice.value;
        document.documentElement.lang = language;
        for (const article of document.querySelectorAll('article')) {
          article.hidden = article.lang !== language;
        }
      });
    }
  </script>
</body>
</html>
"@
[void][IO.Directory]::CreateDirectory($OutputDirectory)
[IO.File]::WriteAllText((Join-Path $OutputDirectory 'index.html'), $page)
