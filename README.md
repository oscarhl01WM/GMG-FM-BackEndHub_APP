# GMG-FM-BackEndHub_APP

Servicios .NET 10 del Hub de Fundación Monge: `backend/Hub.sln` contiene la API, casos de uso, repositorios, modelos y pruebas; `worker/Hub.SyncWorker.sln` contiene el trabajador y sus pruebas. La API usa SQL Server mediante Entity Framework Core y expone contratos HTTP al frontend.

Mantén `GMG-FM-HubDatabase_DB` como carpeta hermana de este repositorio: la API referencia `../GMG-FM-HubDatabase_DB/Hub.Migrations.csproj`, y el proyecto de migraciones referencia proyectos y versiones de paquetes de `backend/`. Se requieren .NET SDK 10 y acceso al feed NuGet corporativo configurado en cada solución; no se versionan credenciales.

Desde `backend/`: `dotnet restore Hub.sln`, `dotnet build Hub.sln --no-restore -m:1`, `dotnet test Hub.sln` y `dotnet run --project src/Hub.Api`. Desde `worker/`: `dotnet restore Hub.SyncWorker.sln`, `dotnet build Hub.SyncWorker.sln --no-restore -m:1` y `dotnet test Hub.SyncWorker.sln`. Configura las conexiones y credenciales por ambiente según las decisiones de TI. El procedimiento de base de datos está en el README de `../GMG-FM-HubDatabase_DB/`.

## Configuración de integración

La API usa `HubSpot:ServiceKey` y `HubSpot:PipelineId` para las consultas a HubSpot. En desarrollo, desde `backend/`, guarda la clave fuera del repositorio mediante `dotnet user-secrets set "HubSpot:ServiceKey" "<TU_SERVICE_KEY>" --project src/Hub.Api/Hub.Api.csproj`. Configura el identificador del pipeline por ambiente y no guardes credenciales reales en código ni archivos versionados.

El worker invoca la API y requiere las variables `HUB_WORKER_API_URL`, `HUB_WORKER_ORIGIN`, `HUB_WORKER_EMAIL` y `HUB_WORKER_PASSWORD`. La URL y el origen deben usar HTTPS; el origen debe corresponder a una autoridad sin ruta. Su inicio programado está pendiente. Las credenciales del worker no son la clave de HubSpot.