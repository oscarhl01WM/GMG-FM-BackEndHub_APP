# GMG-FM-BackEndHub_APP

Servicios .NET 10 del Hub de Fundación Monge: `backend/Hub.sln` contiene la API, casos de uso, repositorios, modelos y pruebas; `worker/Hub.SyncWorker.sln` contiene el trabajador y sus pruebas. La API usa SQL Server mediante Entity Framework Core y expone contratos HTTP al frontend.

Mantén `GMG-FM-HubDatabase_DB` como carpeta hermana de este repositorio: la API referencia `../GMG-FM-HubDatabase_DB/Hub.Migrations.csproj`, y el proyecto de migraciones referencia proyectos y versiones de paquetes de `backend/`. Se requieren .NET SDK 10 y acceso al feed NuGet corporativo configurado en cada solución; no se versionan credenciales.

Desde `backend/`: `dotnet restore Hub.sln`, `dotnet build Hub.sln --no-restore -m:1`, `dotnet test Hub.sln` y `dotnet run --project src/Hub.Api`. Desde `worker/`: `dotnet restore Hub.SyncWorker.sln`, `dotnet build Hub.SyncWorker.sln --no-restore -m:1` y `dotnet test Hub.SyncWorker.sln`. Configura las conexiones y credenciales por ambiente según las decisiones de TI. El procedimiento de base de datos está en el README de `../GMG-FM-HubDatabase_DB/`.

## Configuración de integración

La API usa `HubSpot:ServiceKey` y `HubSpot:PipelineId` para las consultas a HubSpot. En desarrollo, desde `backend/`, guarda la clave fuera del repositorio mediante `dotnet user-secrets set "HubSpot:ServiceKey" "<TU_SERVICE_KEY>" --project src/Hub.Api/Hub.Api.csproj`. Configura el identificador del pipeline por ambiente y no guardes credenciales reales en código ni archivos versionados.

El worker invoca la API y requiere las variables `HUB_WORKER_API_URL`, `HUB_WORKER_ORIGIN`, `HUB_WORKER_EMAIL` y `HUB_WORKER_PASSWORD`. La URL y el origen deben usar HTTPS; el origen debe corresponder a una autoridad sin ruta. Su inicio programado está pendiente. Las credenciales del worker no son la clave de HubSpot.

## Caché de estudiantes de HubSpot

La API mantiene en SQL Server una proyección de los campos autorizados de negocio y contacto y de los propietarios necesarios. Los identificadores de negocio y contacto de `STUDENT` siguen siendo la identidad; un cambio de contacto incrementa su generación e invalida el perfil anterior. La lectura ordinaria de lista y ficha usa la caché y revalida los permisos locales por solicitud. Metadata, actividades, tipos de actividad y sincronización de identidades conservan sus flujos separados.

Un servicio alojado en la API programa un barrido inicialmente y después cada ocho horas; una solicitud también puede señalar un refresco vencido. SQL comparte el calendario, la cola, el lease y el límite indicado por `Retry-After` entre instancias. La API debe permanecer activa: si todas las instancias se detienen, la próxima instancia recupera como máximo una oportunidad atrasada. El worker de sincronización no interviene. El lease se renueva en un ámbito independiente y se verifica junto con la generación de asociación al publicar. Los registros operativos contienen estado y conteos, no datos personales ni credenciales.

Los parámetros no secretos están bajo `StudentCache` en `backend/src/Hub.Api/appsettings.json` y pueden reemplazarse por ambiente mediante la configuración estándar de .NET. Por defecto son: intervalo de 8 horas, cola de 1000 trabajos activos, lotes de hasta 100, lease de 120 segundos con renovación cada 30, sondeo cada 5, hasta 3 intentos de recuperación, separación de 200 ms entre solicitudes, timeout HTTP de 20 segundos y timeout de lectura directa de 30 segundos. La API valida que el intervalo sea de 1 a 8 horas y que la renovación y los tiempos quepan dentro del lease. El ritmo limita esta integración; no representa la cuota total de la cuenta de HubSpot. TI debe ajustar capacidad, cuota y disponibilidad con mediciones acordadas antes de utilizar datos reales.

La lista retorna `202` mientras falta la primera carga; la ficha sin datos válidos retorna `503`. Los datos previos siguen disponibles durante un refresco y, si el origen falla y los componentes usados superan 24 horas, la respuesta permite mostrar un aviso. `POST /api/v1/students/{id}/direct-profile-reads` permite una lectura explícita solo a SuperAdmin, coordinada con el mismo lease y límite, sin sustituir fallos de origen con datos anteriores.

Las migraciones `Hub01StudentCache` y `Hub01StudentCacheProgress`, junto con los scripts incrementales `011-hub-01-cache.sql` y `012-hub-01-cache-progreso.sql`, están en `../GMG-FM-HubDatabase_DB/`. La segunda agrega el cursor del último objetivo confirmado para reanudar sin duplicar conteos. La API no aplica migraciones automáticamente: coordinar esquema y versiones antes de iniciar la API actualizada y seguir el procedimiento de TI para ambientes compartidos. El uso de PII real, la retención, los mapeos CRM, la disponibilidad continua y los umbrales de rendimiento siguen pendientes de validación institucional. Los escenarios y resultados sintéticos están en `../GMG-FM-Hub_APP/specs/E03-acceso-y-estudiantes/HUB-01-CACHE/quickstart.md`.
