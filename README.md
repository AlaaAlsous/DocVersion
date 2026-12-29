# DocVersion

![.NET 10](https://img.shields.io/badge/.NET%2010-512BD4?logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-239120?logo=csharp&logoColor=white)
![ASP.NET Core](https://img.shields.io/badge/ASP.NET%20Core-5C2D91?logo=dotnet&logoColor=white)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-4169E1?logo=postgresql&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-2496ED?logo=docker&logoColor=white)
![Blob Storage](https://img.shields.io/badge/Azure%20Blob%20Storage-0089D6?logo=microsoftazure&logoColor=white)
![Azure Key Vault](https://img.shields.io/badge/Azure%20Key%20Vault-0078D4?logo=microsoftazure&logoColor=white)
![Azure SQL Database](https://img.shields.io/badge/Azure%20SQL%20Database-CC2927?logo=microsoftsqlserver&logoColor=white)
![SignalR](https://img.shields.io/badge/SignalR-512BD4?logo=dotnet&logoColor=white)
![JWT](https://img.shields.io/badge/JWT-000000?logo=jsonwebtokens&logoColor=white)
![Entity Framework Core](https://img.shields.io/badge/EF%20Core-68217A?logo=dotnet&logoColor=white)
![HTML5](https://img.shields.io/badge/HTML5-E34F26?logo=html5&logoColor=white)
![TypeScript](https://img.shields.io/badge/TypeScript-3178C6?logo=typescript&logoColor=white)
![Sass](https://img.shields.io/badge/Sass-CC6699?logo=sass&logoColor=white)
![esbuild](https://img.shields.io/badge/esbuild-FFCF00?logo=esbuild&logoColor=black)
![Node.js](https://img.shields.io/badge/Node.js-43853D?logo=node.js&logoColor=white)
![NPM](https://img.shields.io/badge/NPM-CB3837?logo=npm&logoColor=white)
![Monaco Editor](https://img.shields.io/badge/Monaco%20Editor-007ACC?logo=visualstudiocode&logoColor=white)
![PowerShell](https://img.shields.io/badge/PowerShell-5391FE?logo=powershell&logoColor=white)
![License](https://img.shields.io/badge/License-MIT-green)

<p align="center">
	<img src="DocVersion.Server/wwwroot/Assets/DocVersion-login.png" alt="DocVersion-Login" width="250"/>
</p>

<p align="center">
	<img src="DocVersion.Server/wwwroot/Assets/DocVersion-startsida.png" alt="DocVersion-Startsida" width="600"/>
</p>

<p align="center">
	<img src="DocVersion.Server/wwwroot/Assets/DocVersion-edit.png" alt="DocVersion-Startsida" width="600"/>
</p>

<p align="center">
	<img src="DocVersion.Server/wwwroot/Assets/DocVersion-bin.png" alt="DocVersion-Startsida" width="600"/>
</p>

<p align="center">
	<img src="DocVersion.Server/wwwroot/Assets/DocVersion-Sync.png" alt="DocVersion-Sync" width="600"/>
</p>

## Beskrivning

DocVersion är en komplett lösning för filhantering och versionshistorik. Systemet låter användare lagra, redigera och hantera dokument och filer på ett säkert sätt, där varje ändring automatiskt sparas som en ny version.

**Funktioner:** Ladda upp och ladda ner filer och mappar samt redigera filer direkt i webbläsaren. Skapa, hantera, byta namn på och ta bort filer och mappar. Borttagna filer hamnar i papperskorgen med 30 dagars ångerrätt — återställ eller radera permanent. Dela filer via länk. Visa tidigare versioner och återställ dem. Förhandsgranska textfiler, bilder, video, ljud, PDF, Excel och Word-dokument. Sök bland filer och se metadata för filer och mappar. Allt med stöd för mörkt läge och responsiv design anpassad för både desktop och mobil.

**Säkerhet:** Varje användare loggar in med e-post och lösenord. Du ser bara dina egna filer. Lösenord är hashade, sessioner förblir aktiva med automatisk tokenuppdatering, och inloggningar kan avslutas för att ta bort åtkomst. Rate limiting skyddar mot brute force-attacker.

**Realtid och synkronisering:** Alla ändringar uppdateras direkt för aktiva användare via SignalR. Systemet återansluter automatiskt vid anslutningsbrott. Ett kommandoradsverktyg (CLI) låter dig synkronisera mappar och filer mellan din dator och servern i realtid (pull, push, sync).

**Teknik:** Backend är byggd med ASP.NET Core och Entity Framework Core, med stöd för PostgreSQL och Azure SQL Database. Filer lagras på disk eller i Azure Blob Storage. Applikationen kan köras med Docker eller i Azure App Service. Hemligheter läses från miljövariabler eller Azure Key Vault. Frontend är en webbapplikation med TypeScript. Inbyggd texteditor (Monaco) är integrerad lokalt. Autentisering använder JWT med access token och refresh token i HttpOnly-cookie. Realtidsuppdateringar sker via SignalR.

---

## Arkitektur

Projektet består av tre delar:

- **DocVersion.Server**: Webbservern som hanterar API, autentisering, filer och realtidskommunikation
- **DocVersion.Core**: Gemensam kod och hjälpfunktioner
- **DocVersion.Client**: CLI-verktyg för synkronisering mellan lokal dator och server

### Driftalternativ

Med Docker används PostgreSQL, filer på disk och miljövariabler, se [Egen server med Docker](#egen-server-med-docker).

I Azure används följande tjänster:

- **Azure App Service** → Hosting av backend API och webbläsargränssnitt
- **Azure SQL Database** → Databas för användare, metadata och versionshistorik
- **Azure Blob Storage** → Lagring av filer och filversioner
- **Azure Key Vault** → Säker lagring av connection strings, JWT-nycklar och secrets

---

### Server

- API för inloggning, filhantering och versioner
- PostgreSQL eller Azure SQL Database via Entity Framework Core
- Filuppladdning och hämtning via disk eller Azure Blob Storage
- JWT-baserad autentisering
- SignalR för realtidsuppdateringar
- Säkerhetslager med rate limiting och token-revocation

---

### Webbläsargränssnitt

- Skrivet i TypeScript
- Bundlas till en enda JavaScript-fil
- SCSS för styling
- Monaco Editor hostas lokalt från servern
- Ingen extern CDN-användning

---

### Lagring och versionering

- Metadata lagras i Azure SQL Database, eller i PostgreSQL när `DATABASE_URL` finns
- Filer och versioner lagras i Azure Blob Storage, eller i en mapp på disken när `Storage:Path` finns
- Varje användares filer separeras logiskt i containers/folders
- Versionshistorik kopplas via databasen

---

## Komplett funktionell översikt

### Användarhantering

- Logga in med e-post och lösenord
- Registrera konto med validering
- Refresh token-flöde (automatisk tokenuppdatering)
- Meny under användarens e-post med lösenordsbyte och en hjälpsida om hur appen används
- Visa hur mycket lagring man har och använder, i samma meny
- Byta lösenord, vilket loggar ut andra enheter
- Återställa glömt lösenord med en länk via e-post
- Logout och token-invalidation (RefreshTokenVersion)
- Användar-avatar med initialer i topbaren

### Filutforskare (Explorer)

- Lista filer och mappar — sortering: mappar först, alfabetisk
- Navigera in i mappar och tillbaka med `..`
- Sökfunktion med inline-sökfält (togglas via förstoringsglaset)
- Brödsmulestig (explorer path) visar aktuell mapp
- Långa filnamn trunkeras med `…`
- Knapparna på varje rad visas när man pekar eller trycker på `⋮`, så att filnamnet får plats
- Active state-markering med blå vänsterkant
- Explorer tar minst 40 % av höjden, historik och metadata högst 35 % var. Räcker inte höjden till blir historiken lägre. Det som inte används går till Explorer

### Fil- och mapphantering

- Skapa ny fil
- Skapa ny mapp
- Ladda upp fil
- Ladda upp mapp (inkl. undermappar)
- Uppladdning visar förlopp i procent
- Ladda ner enskild fil
- Ladda ner mapp som ZIP
- Byta namn på fil eller mapp
- Ta bort fil eller mapp (flyttas till papperskorgen)
- Filer och mappar öppnas med tangentbordet: Tab eller piltangenter för att välja, Enter eller mellanslag för att öppna
- Namn som inte fungerar i Windows nekas, till exempel med `:` eller `?`, så att alla filer går att synka

### Papperskorg (Recycle Bin)

- Panel med bin-ikon i explorer-headern
- Lista alla borttagna filer/mappar med storlek, datum och dagar kvar
- **Återställ** enstaka fil/mapp till ursprunglig plats
- **Radera permanent** enstaka fil/mapp med bekräftelsedialog
- **Töm papperskorgen** — knapp i panelens footer, med bekräftelsedialog
- Automatisk tömning av objekt äldre än 30 dagar (bakgrundstjänst)
- Realtidsuppdatering: bin-listan refreshas direkt när något raderas från explorern
- Empty Bin-knappen döljs automatiskt när korgen är tom

### Versionshistorik

- Skapa ny version automatiskt när filinnehåll ändras (SHA-256 jämförelse)
- Lista alla versioner med nummer och tidpunkt
- Bläddra mellan versioner med **Older** och **Newer**
- Navigera historik med tangentbord (`Ctrl+Z` för äldre, `Ctrl+Y` för nyare)
- Återställ vald version (blir nuvarande)

### Preview (Förhandsgranskning)

- Textfiler med radnummer och Monaco Editor-stöd
- Bildvisning (PNG, JPG, GIF, SVG, WebP)
- Videouppspelning (MP4, WebM)
- Ljuduppspelning (MP3, WAV, OGG)
- PDF-visning inbäddad
- Word (.docx)-visning
- Excel (.xlsx)-visning med tabellformat
- Binary fallback-meddelande för ej previewbara filtyper
- Filer som inte går att förhandsgranska, och filer över 100 MB (20 MB för text), laddas inte ner för preview

### Metadata-panel

- Visa fil-/mappinformation: Namn, Typ, Storlek, Skapad, Ändrad, Extension

### Delning (Share)

- Skapa delningslänk för en fil
- Kopiera till urklipp eller dela via Web Share API
- Publik åtkomst via `/api/shared/{token}` utan inloggning
- Länkar gäller i 30 dagar och slutar fungera direkt med **Stop sharing** eller när filen raderas

### Realtidsfunktioner (SignalR)

- Alla filoperationer broadcastas i realtid
- Automatisk reconnect vid anslutningsbrott
- User-scoped events (endast egna filer)
- UI sync vid filändringar, borttagningar och återställningar
- File content header + Share-knapp rensas automatiskt vid delete

### UI/UX-detaljer

- Alla paneler (explorer, history, metadata, bin) har konsekvent header-styling
- Close-knappar (X) är gemensamma pill-formade knappar med hover-effekt
- Ikon-buttons för Delete, Download, History, Rename, Metadata, Search, Share, Bin
- Smooth scrolling på alla scrollbara element
- Dark mode via `prefers-color-scheme: dark`
- Spinner overlay vid API-anrop
- Fel-/success-meddelanden med auto-dismiss
- Gemensam bekräftelsedialog för att ta bort, tömma papperskorgen och sluta dela, med röd knapp för det som inte går att ångra
- Responsiv design anpassad för desktop och mobil
- Kan installeras som app på mobil och dator, med statusfältet i samma färg som topbaren

---

## API-endpoints

### Auth: api/login

- `POST /api/login`
- `GET /api/login/registration`
- `POST /api/login/register`
- `POST /api/login/refresh`
- `POST /api/login/logout`
- `POST /api/login/password`
- `POST /api/login/forgot`
- `POST /api/login/reset`

### Filer: api/files och api/items

- `GET /api/files`
- `GET /api/storage`
- `GET /api/items/{path}`
- `HEAD /api/items/{path}`
- `POST /api/items/{path}`
- `PUT /api/items/{path}`
- `DELETE /api/items/{path}`
- `POST /api/files/rename`
- `GET /api/files/zip/{folder}`
- `POST /api/files/upload-folder`

### Share

- `POST /api/files/share`
- `GET /api/shared/{token}`
- `DELETE /api/shared?filePath={path}`

### Papperskorg: api/files/bin

- `GET /api/files/bin`
- `POST /api/files/bin/restore/{binItemId}`
- `DELETE /api/files/bin/permanent/{binItemId}`
- `DELETE /api/files/bin/empty`

### Historik

- `GET /api/files/history/{path}`
- `GET /api/files/history/{path}?version={n}`
- `POST /api/files/restore/{path}?version={n}`

### SignalR

- Hub: `/api/events/signalr`

---

## DocVersion.Client: Synkroniseringssverktyg

DocVersion.Client är ett verktyg du kör från kommandoraden (terminal) för att automatiskt synkronisera mappar och filer mellan din dator och servern.

### Kommandon

| Kommando | Beskrivning                                                                                  |
| -------- | -------------------------------------------------------------------------------------------- |
| `pull`   | Gör mappen till en kopia av servern. Lokala filer som inte finns på servern raderas          |
| `push`   | Gör servern till en kopia av mappen. Filer som inte finns lokalt flyttas till papperskorgen |
| `sync`   | Synkar ändringar åt båda håll och fortsätter i realtid (SignalR)                             |

När `sync` startar laddas filer som du har skapat eller ändrat lokalt upp. Har samma fil ändrats på båda sidor behåller serverns version namnet, och din sparas som `namn (conflict datum tid)`. Filer som du har raderat lokalt medan `sync` var avstängt laddas ner igen. Tas kontot på servern bort ligger filerna kvar på datorn, och de laddas upp igen om ett nytt konto skapas med samma e-post. Medan `sync` körs görs samma jämförelse var femte sekund, men då raderas filer som du tar bort lokalt även på servern. Mappar som heter `.history` eller `.bin` direkt i den synkade mappen hoppas över, eftersom servern använder de namnen själv.

Flyttar du en fil eller mapp medan `sync` körs följer versionshistoriken med. Filer på servern med namn som inte fungerar i Windows hoppas över med en varning tills du byter namn på dem på webben.

### Användning

1. Bygg programmet som en körbar fil:

   ```powershell
   dotnet publish -c Release --self-contained true -p:PublishSingleFile=true
   ```

2. Gå till `Release` mappen i projektet och kopiera den skapade filen till en valfri mapp.

   På Windows gör skriptet steg 1–3 åt dig. Standardmappen är `C:\MyProgram`, byt med `-Destination`:

   ```powershell
   .\DocVersion.Client\Publish.ps1
   ```

3. Lägg till den mappen i din miljövariabel (PATH) så att du kan köra kommandot från var som helst.
4. Öppna terminalen i mappen du vill synkronisera
5. Kör:
   ```powershell
   DocVersion.Client pull <serverUrl> [email] [password]
   DocVersion.Client push <serverUrl> [email] [password]
   DocVersion.Client sync <serverUrl> [email] [password]
   ```

---

## Projektstruktur

```text
DocVersion/
├─ DocVersion.sln
├─ package.json
├─ package-lock.json
├─ Dockerfile
├─ .dockerignore
├─ .gitignore
├─ README.md
├─ DocVersion.Core/
│  ├─ Helpers/
│  └─ Models/
│     └─ EventsType.cs
├─ DocVersion.Client/
│  └─ Program.cs
└─ DocVersion.Server/
   ├─ Program.cs
   ├─ appsettings.json
   ├─ appsettings.Development.json
   ├─ tsconfig.json
   ├─ web.config
   ├─ Deploy.ps1
   ├─ Controllers/
   │  ├─ LoginController.cs
   │  ├─ FilesController.cs
   │  └─ SharedController.cs
   ├─ Data/
   │  ├─ AppDbContext.cs
   │  ├─ PostgresAppDbContext.cs
   │  └─ PostgresConnection.cs
   ├─ Hubs/
   │  └─ EventHub.cs
   ├─ Migrations/
   │  └─ Postgres/
   ├─ Models/
   │  ├─ UserAccount.cs
   │  ├─ FileHistory.cs
   │  ├─ ShareLink.cs
   │  └─ BinItem.cs
   ├─ Security/
   │  ├─ AccountSessions.cs
   │  ├─ AuthSetup.cs
   │  ├─ JwtOptions.cs
   │  ├─ JwtService.cs
   │  ├─ NameUserIdProvider.cs
   │  └─ SecurityHeaders.cs
   ├─ Services/
   │  ├─ FilePathException.cs
   │  ├─ FileService.cs
   │  ├─ FileStorage.cs
   │  ├─ BlobStorageService.cs
   │  ├─ DiskFileStorage.cs
   │  ├─ BinCleanupService.cs
   │  └─ PasswordResetMailer.cs
   ├─ src/
   │  ├─ auth.ts
   │  ├─ bin.ts
   │  ├─ confirm.ts
   │  ├─ display.ts
   │  ├─ encoding.ts
   │  ├─ excel-worker.ts
   │  ├─ files.ts
   │  ├─ history.ts
   │  ├─ index.ts
   │  ├─ messages.ts
   │  ├─ menu.ts
   │  ├─ password.ts
   │  ├─ preview.ts
   │  ├─ signalr.ts
   │  ├─ state.ts
   │  ├─ utils.ts
   │  └─ styles.scss
   └─ wwwroot/
      ├─ index.html
      ├─ manifest.webmanifest
      ├─ css/
      ├─ js/
      │  └─ vendor/
      │     └─ scripts/
      │        └─ sync-monaco.mjs
      └─ Assets/
```

---

## Lokal utveckling

### Krav

- .NET SDK 10
- Node.js och npm
- SQL Server LocalDB (följer med Visual Studio)

Inget Azure-konto behövs. Lokalt används databasen `DocVersionDev` i LocalDB och lagringsemulatorn Azurite, som installeras med `npm install`.

### Starta

```powershell
npm install
npm run dev
```

Öppna sedan `http://localhost:5053` och registrera ett konto. `npm run dev` startar Azurite, bygger frontend och kör servern i watch-läge.

Om du startar servern från Visual Studio behöver du först köra `npm run build` och sedan ha `npm run dev-storage` igång i en egen terminal.

Filer sparas i `.azurite/`. Ta bort den mappen och databasen `DocVersionDev` tillsammans för att börja om från början.

---

## Deployment

### Azure

Automatisk deploy med PowerShell:

```powershell
.\DocVersion.Server\Deploy.ps1
```

Skriptet:

1. Bygger frontend (SCSS + JS + Monaco)
2. Publicerar backend (`dotnet publish -c Release`)
3. Zippar publish-mappen
4. Deployar till Azure via `az webapp deployment source config-zip`

Skriptet kan köras från vilken mapp som helst och stannar om något steg misslyckas.

### Egen server med Docker

`Dockerfile` i roten bygger frontend och server, och appen lyssnar på port 8080. Med PostgreSQL och filer på disk behövs varken Key Vault eller Blob Storage.

| Inställning | Värde |
|---|---|
| Port | `8080` |
| Volym | `/app/Data` |
| `DATABASE_URL` | PostgreSQL-adressen, till exempel `postgres://user:password@host:5432/db` |
| `Jwt__Key` | En lång slumpad hemlighet |
| `PublicUrl` | Appens adress, som länken i mejlet för glömt lösenord pekar på |
| `ClientIpHeader` | Headern där en proxy framför appen skickar besökarens IP-adress, så att inloggningsgränsen räknas per besökare. Utelämna den utan proxy |
| `Smtp__UserName`, `Smtp__Password` | Valfritt, för glömt lösenord |
| `ADMIN_API_KEY` | Valfritt, nyckeln för App Admin (minst 32 tecken). Utan den är admin-delen avstängd |

Filerna sparas i `/app/Data/files` (`Storage__Path`). Utan volym försvinner de vid nästa deploy. Tabellerna skapas när appen startar.

PostgreSQL har egna migrationer i `Migrations/Postgres`. Efter en ändring i modellerna skapas en migration för varje databas, i mappen `DocVersion.Server`:

```powershell
dotnet ef migrations add <Namn> --context AppDbContext
$env:DATABASE_URL = "postgres://design:design@localhost:5432/design"
dotnet ef migrations add <Namn> --context PostgresAppDbContext --output-dir Migrations/Postgres
Remove-Item Env:DATABASE_URL
```

Adressen behöver ingen databas. Den talar bara om att PostgreSQL ska användas.

#### Styra appen från App Admin

Med `ADMIN_API_KEY` startar en admin-del på port `8090`. Där kan App Admin läsa status, ändra lagringsgränser, öppna eller stänga för nya konton och skapa inbjudningskoder som fungerar en gång i 7 dagar. Där kan App Admin också lista kontona och ta bort dem.

- Listan visar varje kontos e-postadress, när det skapades och hur mycket det lagrar. Lösenord, filnamn och innehåll visas aldrig.
- Ett borttaget konto försvinner med alla filer, versioner, delningslänkar och papperskorgen. Personen loggas ut direkt på alla enheter, och pågående uppladdningar avbryts. Det går inte att ångra.
- Porten ska bara nås inom serverns interna nätverk. Lägg den aldrig under **Ports Exposes** eller **Port Mappings** i Coolify.
- Tills en inställning ändras från App Admin är nya konton öppna för alla, och lagringsgränserna i konfigurationen gäller. Därefter gäller de sparade värdena i databasen, även efter en omstart.

---

## Konfiguration

I Azure läser servern hemligheter från Azure Key Vault (`KeyVaultUrl` i `appsettings.json`):

- `SqlConnectionString` — databasanslutning
- `Jwt-Key` — JWT-signeringsnyckel
- `AzureBlob-ConnectionString` — blob-lagring
- `Smtp-Password` — lösenord för e-post (valfri)

Lokalt (development) är `KeyVaultUrl` tom, och samma värden läses från `appsettings.Development.json` i stället. När `DATABASE_URL` finns används inte Key Vault, se [Egen server med Docker](#egen-server-med-docker).

Varje användare får lagra 1024 MB, och alla användare tillsammans 5120 MB (`Storage:MaxMegabytesTotal`). Alla versioner räknas, även för filer i papperskorgen. Gränsen per användare ändras med `Storage:MaxMegabytesPerUser` i `appsettings.json`, eller med `Storage__MaxMegabytesPerUser` i App Service.

### E-post för glömt lösenord

E-post skickas med SMTP. Så här används ett gratis Gmail-konto:

1. Slå på tvåstegsverifiering i Google-kontot och skapa ett applösenord på `https://myaccount.google.com/apppasswords`.
2. Spara applösenordet utan mellanslag i Key Vault som `Smtp-Password`.
3. Lägg till `Smtp__UserName` med Gmail-adressen i App Service.

En annan leverantör väljs med `Smtp:Host` och `Smtp:Port`, och avsändaradressen med `Smtp:From`. `PublicUrl` är adressen som länken i mejlet pekar på. Lokalt, utan SMTP, skrivs länken i terminalen i stället.

---

## Säkerhet

- PasswordHasher för hash och verify
- JWT med validering av issuer, audience, lifetime och signing key
- Refresh token i HttpOnly-cookie med SameSite=Strict
- RefreshTokenVersion för revocation vid logout och lösenordsbyte
- Varje anrop kontrollerar att kontot finns kvar, så inloggningar till ett borttaget konto slutar fungera direkt (`Security/AccountSessions.cs`)
- Länkar för glömt lösenord gäller en gång och i 30 minuter, och högst ett mejl per adress skickas var femte minut
- Content-Security-Policy och andra säkerhetsheaders (`Security/SecurityHeaders.cs`)
- Rate limiter för inloggning, registrering och lösenordsbyte (10 requests/minut per IP-adress)
- Eventflöde scoped per användare i SignalR
- Entity Framework migrationer körs automatiskt vid startup

---

## English Summary

DocVersion is a cloud-based document management system that provides file storage with full version history. It allows users to upload, edit, download, and organize files and folders through a web interface. Every change is automatically saved as a new version, making it possible to restore previous states at any time.

The system is secure and uses authentication with login and password. It also supports real-time updates so that all changes are instantly reflected for active users.

The backend stores metadata and version history in PostgreSQL or Azure SQL Database, and files on disk or in Azure Blob Storage. It runs with Docker or on Azure App Service. Sensitive configuration such as connection strings and security keys is read from environment variables or Azure Key Vault.

## Utvecklare

**Alaa Alsous**
