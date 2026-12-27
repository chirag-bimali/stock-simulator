# Windows local setup

This guide starts Stock Playground locally on Windows with PostgreSQL, the .NET API, and the Vite frontend. It is based on the checked-in project configuration; the Windows-specific commands have not been run on Windows as part of this change.

## Requirements

Install these tools and make sure their command-line executables are available in PowerShell:

- **Git for Windows** — [download](https://git-scm.com/download/win)
- **.NET 8 SDK** (not only the runtime) — [download](https://dotnet.microsoft.com/download/dotnet/8.0). The API targets `net8.0`.
- **Node.js and npm** — install Node.js **22.12.0 or newer**, or Node.js **20.19.0 or newer within the 20.x line**. These satisfy the Node engine in the Vite version locked by `frontend/package-lock.json` (lockfile version 3). npm is installed with Node.js.
- **PostgreSQL 14 or newer** — [Windows downloads](https://www.postgresql.org/download/windows/). The API uses PostgreSQL, including PostgreSQL's `date_bin` SQL function.

Check the command-line tools after installation (close and reopen PowerShell first if PATH has not refreshed):

```powershell
git --version
dotnet --list-sdks
node --version
npm --version
psql --version
```

The repository's frontend dependencies are pinned by `frontend/package-lock.json`; use `npm ci` rather than `npm install`. The backend's NuGet dependencies are restored by `dotnet restore` from its project file.

## Get the source

```powershell
git clone https://github.com/chirag-bimali/stock-simulator.git
Set-Location .\stock-simulator
```

If you already have a checkout, open PowerShell in its root instead.

## Prepare a local PostgreSQL database

The examples below use the local PostgreSQL service on `127.0.0.1:5432`, database `stock_exchange`, and login role `stockapp`.

1. Find and start the Windows service installed by PostgreSQL. Service names vary by installed PostgreSQL major version:

   ```powershell
   Get-Service -Name 'postgresql*'
   # If it is stopped, substitute the service name shown above:
   Start-Service -Name 'postgresql-x64-17'
   ```

   Starting a service may require an elevated PowerShell. You can also start it from the Windows Services app. If `psql` is not on PATH, use the installed PostgreSQL `bin` directory, for example `C:\Program Files\PostgreSQL\17\bin\psql.exe`, or add that directory to PATH for this PowerShell session.

2. Connect as the PostgreSQL administrator created by the installer. `psql` will prompt for that administrator's password:

   ```powershell
   psql -h 127.0.0.1 -p 5432 -U postgres -d postgres
   ```

3. At the `psql` prompt, create a dedicated application role and an empty database owned by it. Replace the sample password with a local-only password you choose, and use that same value for the API connection below. Do not put an actual password in source control.

   ```sql
   CREATE ROLE stockapp WITH LOGIN PASSWORD 'replace-with-your-local-password';
   CREATE DATABASE stock_exchange OWNER stockapp;
   \q
   ```

   Run these statements only for a fresh local setup. If the role or database already exists, do not drop or overwrite it; inspect it or choose a separate local database instead.

4. Confirm the application role can connect (enter the same local password when prompted):

   ```powershell
   psql -h 127.0.0.1 -p 5432 -U stockapp -d stock_exchange -c "select current_database(), current_user;"
   ```

## Restore packages and start the API

Open a **first PowerShell terminal** at the repository root. The environment variables below apply to this terminal and the API process started from it. Keep the password consistent with the PostgreSQL role; avoid a semicolon in this simple connection-string value.

```powershell
Set-Location .\backend
$env:ConnectionStrings__Default = 'Host=127.0.0.1;Port=5432;Database=stock_exchange;Username=stockapp;Password=replace-with-your-local-password'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5080'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
# Local development signing key. Generating a new one invalidates earlier logins.
$key = New-Object byte[] 32
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$rng.GetBytes($key)
$rng.Dispose()
$env:Jwt__Secret = [Convert]::ToBase64String($key)
dotnet restore .\src\StockExchange.Api\StockExchange.Api.csproj
dotnet run --project .\src\StockExchange.Api\StockExchange.Api.csproj --no-launch-profile
```

`ConnectionStrings__Default` is the ASP.NET Core environment-variable override for `ConnectionStrings:Default`; the checked-in `appsettings.json` does not provide a connection string. The API reads `ASPNETCORE_URLS` for its listening URL. Binding it to `127.0.0.1` keeps this local development instance off other network interfaces.

On its first start against a **fresh, empty database**, the API creates its tables, adds its payment tables, and seeds demo exchange data. Startup is not a general database migration: `EnsureCreated` does not upgrade an existing application schema. Use a dedicated local database, not a shared or valuable database. Existing local data is not automatically reset; keep it if you want to preserve it. While the API runs, its background workers can update the simulated market and open due IPOs.

## Restore frontend packages and start the web app

Open a **second PowerShell terminal** at the repository root:

```powershell
Set-Location .\frontend
npm ci
npm run dev
```

The checked-in Vite config binds the dev server to `127.0.0.1` and enables `strictPort`, so it stays loopback-only and fails rather than silently choosing another port if `5173` is occupied. Vite proxies `/api` requests to `http://127.0.0.1:5080`, so keep the API running in the first terminal.

## Verify and use it

With both terminals still running, open:

- Web app: <http://127.0.0.1:5173>
- API health check: <http://127.0.0.1:5080/api/health> (should return JSON with `status` set to `ok`)
- Swagger UI: <http://127.0.0.1:5080/swagger>

Demo accounts are listed in the [README](../README.md#demo-accounts). All exchange balances are virtual.

Stop either server with **Ctrl+C** in its own terminal. PostgreSQL data stays in the local database between runs.

## Payments are optional

You do not need payment-provider credentials to run the app. The exchange uses virtual money; the mock bank-transfer option is available for local wallet testing. eSewa and Khalti are sandbox-only integrations and require sandbox credentials plus fixed public HTTPS API and frontend origins configured on the API. A provider cannot reach a callback hosted only at `localhost`, so those provider checkouts are not a local-only setup. Never put provider credentials in frontend settings or commit them.

## Troubleshooting

- **`psql` is not recognized:** add the installed PostgreSQL `bin` directory to PATH or run `psql.exe` by its full path.
- **PostgreSQL connection refused:** check that the PostgreSQL Windows service is running and listening on port `5432`; make sure the API connection string uses the same role/password created above.
- **API cannot connect to PostgreSQL:** confirm `$env:ConnectionStrings__Default` is set in the API terminal and that the role can connect using the verification command above. Do not point the app at an existing database you need to preserve.
- **`npm ci` reports an unsupported Node engine:** check `node --version` and install a supported Node version listed under Requirements; then reopen PowerShell.
- **Port `5080` or `5173` is already in use:** stop the old local server before retrying. The frontend proxy expects the API at `127.0.0.1:5080`.
- **No demo data appears:** seeding runs only when the database has no stocks. For a safe test, create a new empty local database; do not delete data from a database you care about.
