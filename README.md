# GMG-FM-BackEndHub_APP

Servicios .NET 10 del Hub de Fundación Monge: `backend/Hub.sln` contiene la API, casos de uso, repositorios, modelos y pruebas; `worker/Hub.SyncWorker.sln` contiene el trabajador y sus pruebas. La API usa SQL Server mediante Entity Framework Core y expone contratos HTTP al frontend.

Mantén `GMG-FM-HubDatabase_DB` como carpeta hermana de este repositorio: la API referencia `../GMG-FM-HubDatabase_DB/Hub.Migrations.csproj`, y el proyecto de migraciones referencia proyectos y versiones de paquetes de `backend/`. Se requieren .NET SDK 10 y acceso al feed NuGet corporativo configurado en cada solución; no se versionan credenciales.

Desde `backend/`: `dotnet restore Hub.sln`, `dotnet build Hub.sln --no-restore -m:1`, `dotnet test Hub.sln` y `dotnet run --project src/Hub.Api`. Desde `worker/`: `dotnet restore Hub.SyncWorker.sln`, `dotnet build Hub.SyncWorker.sln --no-restore -m:1` y `dotnet test Hub.SyncWorker.sln`. Configura las conexiones y credenciales por ambiente según las decisiones de TI. El procedimiento de base de datos está en el README de `../GMG-FM-HubDatabase_DB/`.

## Configuración de integración

La API usa `HubSpot:ServiceKey` y `HubSpot:PipelineId` para las consultas a HubSpot. En desarrollo, desde `backend/`, guarda la clave fuera del repositorio mediante `dotnet user-secrets set "HubSpot:ServiceKey" "<TU_SERVICE_KEY>" --project src/Hub.Api/Hub.Api.csproj`. Configura el identificador del pipeline por ambiente y no guardes credenciales reales en código ni archivos versionados.

El worker invoca la API y requiere las variables `HUB_WORKER_API_URL`, `HUB_WORKER_ORIGIN`, `HUB_WORKER_EMAIL` y `HUB_WORKER_PASSWORD`. La URL y el origen deben usar HTTPS; el origen debe corresponder a una autoridad sin ruta. Su inicio programado está pendiente. Las credenciales del worker no son la clave de HubSpot.

## Caché de estudiantes de HubSpot

La API mantiene en SQL Server una proyección de los campos autorizados de negocio y contacto y de los propietarios necesarios. Los identificadores de negocio y contacto de `STUDENT` siguen siendo la identidad; un cambio de contacto incrementa su generación e invalida el perfil anterior. La lectura ordinaria de lista y ficha usa la caché y revalida los permisos locales por solicitud. Metadata, actividades, tipos de actividad y sincronización de identidades conservan sus flujos separados.

La asignación de rutas de RUT-03 usa la misma caché para seleccionar estudiantes, mostrar sus nombres y obtener el estado y la coordinación necesarios para autorizar y revalidar cada negocio. Cuando falta información necesaria, el flujo informa indisponibilidad y solicita el refresco mediante la cola de la caché. Si una falla de actualización deja datos utilizados con más de 24 horas, la selección y la revisión muestran un aviso. Los cambios de HubSpot se observan después del refresco, no en cada asignación.

Un servicio alojado en la API programa un barrido inicialmente y después cada ocho horas; una solicitud también puede señalar un refresco vencido. SQL comparte el calendario, la cola, el lease y el límite indicado por `Retry-After` entre instancias. La API debe permanecer activa: si todas las instancias se detienen, la próxima instancia recupera como máximo una oportunidad atrasada. El worker de sincronización no interviene. El lease se renueva en un ámbito independiente y se verifica junto con la generación de asociación al publicar. Los registros operativos contienen estado y conteos, no datos personales ni credenciales.

Los parámetros no secretos están bajo `StudentCache` en `backend/src/Hub.Api/appsettings.json` y pueden reemplazarse por ambiente mediante la configuración estándar de .NET. Por defecto son: intervalo de 8 horas, cola de 1000 trabajos activos, lotes de hasta 100, lease de 120 segundos con renovación cada 30, sondeo cada 5, hasta 3 intentos de recuperación, separación de 200 ms entre solicitudes, timeout HTTP de 20 segundos y timeout de lectura directa de 30 segundos. La API valida que el intervalo sea de 1 a 8 horas y que la renovación y los tiempos quepan dentro del lease. El ritmo limita esta integración; no representa la cuota total de la cuenta de HubSpot. TI debe ajustar capacidad, cuota y disponibilidad con mediciones acordadas antes de utilizar datos reales.

La lista retorna `202` mientras falta la primera carga; la ficha sin datos válidos retorna `503`. Los datos previos siguen disponibles durante un refresco y, si el origen falla y los componentes usados superan 24 horas, la respuesta permite mostrar un aviso. `POST /api/v1/students/{id}/direct-profile-reads` permite una lectura explícita solo a SuperAdmin, coordinada con el mismo lease y límite, sin sustituir fallos de origen con datos anteriores.

Las migraciones `Hub01StudentCache` y `Hub01StudentCacheProgress`, junto con los scripts incrementales `011-hub-01-cache.sql` y `012-hub-01-cache-progreso.sql`, están en `../GMG-FM-HubDatabase_DB/`. La segunda agrega el cursor del último objetivo confirmado para reanudar sin duplicar conteos. La API no aplica migraciones automáticamente: coordinar esquema y versiones antes de iniciar la API actualizada y seguir el procedimiento de TI para ambientes compartidos. El uso de PII real, la retención, los mapeos CRM, la disponibilidad continua y los umbrales de rendimiento siguen pendientes de validación institucional. Los escenarios y resultados sintéticos están en `../GMG-FM-Hub_APP/specs/E03-acceso-y-estudiantes/HUB-01-CACHE/quickstart.md`.

## Resultados individuales SEG-01 y SEG-02

La API incorpora captura y evaluación local usando el snapshot de cada asignación, revisiones de valores y consulta de historial de notas para Super admin o Coordinación de cartera propia o cobertura vigente. Cada solicitud revalida sesión y autorización; las mutaciones comparten transacción con revisión y auditoría. SEG-04 agrega el envío individual durable y conserva separadas la confirmación de escritura y la verificación sin escritura. El envío real permanece deshabilitado mientras no se configuren y verifiquen las condiciones descritas abajo.

La protección requiere la guardia institucional `ACTIVITY_SYNC_CAPABILITY`. Sin un estado autoritativo verificado, la lectura y el guardado de resultados fallan cerrados. La activación futura de SEG-04 o una importación de confirmaciones debe coordinarse con el bloqueo de esa guardia y aportar un proveedor confiable. Las migraciones y scripts `017` y `018` se revisan y aplican según el procedimiento del repositorio de base de datos; no se aplican al iniciar la API. La validación de carreras en SQL descartable, el uso de datos reales y las reglas P-07 no acordadas siguen pendientes.

## Envío individual SEG-04

El destino es `StudentRecord.HubspotDealId`; la escritura usa la misma cuenta `HubSpot:ServiceKey` y el mismo `HubSpot:PipelineId`. La API verifica el ID devuelto, el estado activo, el pipeline y que el negocio no esté archivado antes de escribir. Las selecciones múltiples agregan opciones faltantes sin borrar las existentes; los campos opcionales vacíos se omiten. No se reintenta automáticamente una escritura con resultado incierto.

El envío y la lectura de evidencia no dependen de configuraciones manuales de habilitación o declaración de historial. No se configura ni aprueba cada tipo por separado. Al enviar se comprueban las propiedades vinculadas contra el tipo y los metadatos vigentes de HubSpot; si faltan o sus tipos u opciones ya no coinciden, el Hub informa el error y no registra una escritura confirmada.

El lector usa la evidencia existente y valida su coherencia, el estado SQL y las barreras de operaciones; si estos datos no son verificables, la lectura y edición fallan de forma conservadora. La ausencia de evidencia se interpreta según la información disponible en la base: retirar la declaración manual no verifica ni recupera el historial que pudiera faltar. Si no se puede verificar la propiedad principal de una asignación, el envío no se ofrece.

Aplicar en orden los scripts de base de datos `020-seg01-inicializacion-capacidad.sql` y `021-seg-04-envios.sql` antes de iniciar esta versión. Ya se aplicaron en la base local `HubFM` en `.\SQLEXPRESS`; otros ambientes siguen el procedimiento de TI. Al iniciar la API, el proceso de fondo puede procesar solicitudes ya en cola; una operación en curso puede terminar aunque el proceso se detenga. Un resultado incierto conserva sus barreras hasta su conciliación. Las pruebas unitarias no sustituyen las carreras SQL, las pruebas de ambiente o la validación de escritura real.


### REP-02 en desarrollo local

El script 022-rep-02-cache-periodo.sql se aplicó en la base local HubFM de .\SQLEXPRESS. La consulta REP-02 está disponible sin una opción de habilitación manual. La API local se recompiló y reinició con el perfil Hub.Api; la aplicación HTTPS también se reinició. HUB-01-D02 fue aprobada por el responsable; las comprobaciones técnicas de la integración real no se declaran ejecutadas.


## Asignación adicional RUT-04

La API permite revisar y asignar actividades existentes a negocios autorizados, individualmente o en grupo, con o sin ruta. Reutiliza snapshots y staging de filas/vínculos de RUT-03. Cada negocio se guarda junto con su auditoría en una transacción y un ámbito propios; las actividades activas conservan identidad y resultados. Extra se deriva de la relación vigente, sin un indicador persistido ni aportes al avance de ruta.

Un fallo individual comprobado permite continuar tras rollback; un cambio de catálogo o una falla compartida detiene el resto conservando commits anteriores. Un commit incierto se informa como resultado desconocido. La revisión y el resumen son transitorios: no hay store del lote, recuperación ni reenvío automático. La persona consulta fichas y realiza una selección/revisión nueva. Se agregan catálogo, IDs filtrados, revisión y confirmación individual/grupal; el GET de ficha conserva sus campos y añade capacidad y relación.

No se modificó el esquema ni se generó una migración de RUT-04. Las pruebas SQL usan `HUB_RUT04_TEST_CONNECTION` con base descartable exclusiva `HubRut04Test_<GUID>` en loopback, separada de las suites existentes. Resultados y casos SQL: [verificación RUT-04](../GMG-FM-Hub_APP/specs/E04-rutas-y-asignaciones/RUT-04/verificacion.md). La habilitación institucional y la retención siguen sus decisiones propias.
