<#
    Creates the database if needed, then applies database\*.sql scripts that have not been applied yet, in name
    order, and records them in dbo.SchemaMigrations. Safe to run any time.

        powershell -ExecutionPolicy Bypass -File .\update-db.ps1 [-SqlServer localhost] [-Database ecordiaassess]
#>
[CmdletBinding()]
param(
    [string]$SqlServer,
    [string]$Database = 'ecordiaassess'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

if (-not $SqlServer) {
    if (Get-Service -Name 'MSSQLSERVER' -ErrorAction SilentlyContinue) { $SqlServer = 'localhost' }
    elseif (Get-Service -Name 'MSSQL$SQLEXPRESS' -ErrorAction SilentlyContinue) { $SqlServer = 'localhost\SQLEXPRESS' }
    else { $SqlServer = '(localdb)\MSSQLLocalDB' }
}

function Invoke-Sql([string]$conn, [string]$sql, [switch]$Scalar) {
    $c = New-Object System.Data.SqlClient.SqlConnection $conn
    $c.Open()
    try {
        $result = $null
        foreach ($batch in ([regex]::Split($sql, '^[ \t]*GO[ \t]*\r?$', 'Multiline, IgnoreCase') | Where-Object { $_.Trim() })) {
            $cmd = $c.CreateCommand()
            $cmd.CommandText = $batch
            $cmd.CommandTimeout = 300
            if ($Scalar) { $result = $cmd.ExecuteScalar() } else { [void]$cmd.ExecuteNonQuery() }
        }
        return $result
    }
    finally { $c.Close() }
}

$master = "Server=$SqlServer;Database=master;Integrated Security=True;TrustServerCertificate=True"
Invoke-Sql $master "IF DB_ID(N'$Database') IS NULL CREATE DATABASE [$Database];"

$conn = "Server=$SqlServer;Database=$Database;Integrated Security=True;TrustServerCertificate=True"
Invoke-Sql $conn @"
IF OBJECT_ID(N'dbo.SchemaMigrations') IS NULL
    CREATE TABLE dbo.SchemaMigrations (Name nvarchar(200) NOT NULL PRIMARY KEY, AppliedUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME());
"@

foreach ($file in Get-ChildItem -Path (Join-Path $root 'database') -Filter '*.sql' | Sort-Object Name) {
    $applied = Invoke-Sql $conn -Scalar "SELECT COUNT(*) FROM dbo.SchemaMigrations WHERE Name = N'$($file.Name)'"
    if ($applied -gt 0) { continue }
    Write-Host "    Applying $($file.Name)..."
    Invoke-Sql $conn (Get-Content -Path $file.FullName -Raw)
    Invoke-Sql $conn "INSERT dbo.SchemaMigrations (Name) VALUES (N'$($file.Name)')"
}
Write-Host "    Database $Database on $SqlServer is up to date." -ForegroundColor Green
