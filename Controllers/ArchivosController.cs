using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ProyectoPAE.Models;
using ProyectoPAE.Servicios;

namespace ProyectoPAE.Controllers
{
    /// <summary>
    /// Controlador centralizado para servir documentos de /uploads con validación física,
    /// control de acceso estricto para datos sensibles de menores (Decreto 1074/2015),
    /// control de caché y registro en logs de auditoría.
    /// </summary>
    public class ArchivosController : Controller
    {
        private const string MensajeNoDisponible =
            "El documento solicitado no está disponible físicamente en el servidor de archivos. Contacte al administrador del PAE.";

        private const string MensajeAccesoDenegado =
            "Acceso denegado (403): Este documento contiene datos sensibles/confidenciales de menores de edad (Decreto 1074 de 2015). Solo el acudiente autorizado y los roles permitidos pueden consultarlo.";

        private readonly IWebHostEnvironment _env;
        private readonly ILogger<ArchivosController> _logger;
        private readonly ApplicationDbContext _context;
        private static readonly FileExtensionContentTypeProvider _mimeProvider = new();

        public ArchivosController(IWebHostEnvironment env, ILogger<ArchivosController> logger, ApplicationDbContext context)
        {
            _env = env;
            _logger = logger;
            _context = context;
        }

        [HttpGet("/uploads/{*ruta}")]
        public async Task<IActionResult> ObtenerArchivo(string? ruta)
        {
            var rutaLimpia = (ruta ?? string.Empty).Replace('\\', '/').TrimStart('/');
            string? rutaFisica = null;

            try
            {
                if (string.IsNullOrWhiteSpace(rutaLimpia) || rutaLimpia.Contains(".."))
                    throw new FileNotFoundException("Ruta de archivo vacía o inválida.", rutaLimpia);

                var baseUploads = Path.GetFullPath(Path.Combine(_env.WebRootPath, "uploads"));
                rutaFisica = Path.GetFullPath(Path.Combine(baseUploads, rutaLimpia));

                // Prevenir path traversal fuera de wwwroot/uploads
                if (!rutaFisica.StartsWith(baseUploads + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException($"Intento de acceso fuera de uploads: {rutaLimpia}");

                // Control de acceso para documentos sensibles / confidenciales de menores de edad
                string rutaWeb = "/uploads/" + rutaLimpia;
                if (!await TieneAutorizacionDocumentoAsync(rutaWeb))
                {
                    RegistrarIncidenteAuditoria(rutaLimpia, rutaFisica, new UnauthorizedAccessException("Acceso no autorizado a documento sensible/confidencial de menor de edad."), "403_ACCESO_DENEGADO_DATO_MENOR");
                    Response.StatusCode = StatusCodes.Status403Forbidden;
                    Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";

                    bool esAjax403 = Request.Headers["X-Requested-With"] == "XMLHttpRequest" ||
                                     Request.Headers["Accept"].ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);
                    if (esAjax403)
                        return StatusCode(StatusCodes.Status403Forbidden, new { success = false, message = MensajeAccesoDenegado });

                    ViewBag.MensajeError = MensajeAccesoDenegado;
                    ViewBag.RutaSolicitada = rutaWeb;
                    return View("NoDisponible");
                }

                if (!System.IO.File.Exists(rutaFisica))
                    throw new FileNotFoundException("El archivo no existe físicamente en el servidor.", rutaFisica);

                if (!_mimeProvider.TryGetContentType(rutaFisica, out var contentType))
                    contentType = "application/octet-stream";

                // Evitar que navegador o proxy/CDN (Cloudflare) sirvan copias en caché si el archivo se elimina luego
                Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                Response.Headers["Pragma"] = "no-cache";
                Response.Headers["Expires"] = "0";

                return PhysicalFile(rutaFisica, contentType);
            }
            catch (Exception ex)
            {
                RegistrarIncidenteAuditoria(rutaLimpia, rutaFisica, ex, "404_ARCHIVO_NO_DISPONIBLE");

                Response.StatusCode = StatusCodes.Status404NotFound;
                Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";

                bool esAjax = Request.Headers["X-Requested-With"] == "XMLHttpRequest" ||
                              Request.Headers["Accept"].ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);

                if (esAjax)
                {
                    return NotFound(new { success = false, message = MensajeNoDisponible });
                }

                ViewBag.MensajeError = MensajeNoDisponible;
                ViewBag.RutaSolicitada = "/uploads/" + rutaLimpia;
                return View("NoDisponible");
            }
        }

        private async Task<bool> TieneAutorizacionDocumentoAsync(string rutaWeb)
        {
            try
            {
                _context.AsegurarEsquemaDocumentos();

                var doc = await _context.Documentos.AsNoTracking()
                    .FirstOrDefaultAsync(d => d.ArchivoUrl == rutaWeb);

                if (doc == null)
                {
                    var ver = await _context.DocumentoVersiones.AsNoTracking()
                        .FirstOrDefaultAsync(v => v.ArchivoUrl == rutaWeb);
                    if (ver != null)
                        doc = await _context.Documentos.AsNoTracking().FirstOrDefaultAsync(d => d.IdDocumento == ver.IdDocumento);
                }

                bool esSensibleMenor = doc != null && (
                    doc.TipoDocumento.Equals("extracurriculares", StringComparison.OrdinalIgnoreCase) ||
                    await _context.DocumentoEtiquetas.AsNoTracking().AnyAsync(e =>
                        e.IdDocumento == doc.IdDocumento &&
                        (e.Etiqueta.Contains("Estado Crítico") ||
                         e.Etiqueta.Contains("Confidencial") ||
                         e.Etiqueta.Contains("Sensible") ||
                         e.Etiqueta.Contains("Restringido"))));

                if (!esSensibleMenor && rutaWeb.StartsWith("/uploads/extracurriculares/", StringComparison.OrdinalIgnoreCase))
                    esSensibleMenor = true;

                if (!esSensibleMenor)
                    return true;

                int? userId = HttpContext.Session.GetInt32("UserId");
                string rol = Permisos.RolActual(HttpContext);

                if (!userId.HasValue || string.IsNullOrEmpty(rol))
                    return false;

                // Roles autorizados institucionalmente
                if (rol == "admin" || rol == "coordinador" || rol == "docente")
                    return true;

                // Acudiente: autorizado únicamente para documentos de sus hijos vinculados
                if (rol == "acudiente" && doc != null)
                {
                    var hijos = AccesoEstudiantes.IdsHijos(_context, userId.Value);
                    return hijos.Contains(doc.IdUsuarioAutor);
                }

                // Estudiantes y terceros no vinculados no tienen autorización
                return false;
            }
            catch
            {
                return false;
            }
        }

        private void RegistrarIncidenteAuditoria(string rutaSolicitada, string? rutaFisica, Exception ex, string codigoEvento = "404_ARCHIVO_NO_DISPONIBLE")
        {
            var userId = HttpContext.Session.GetInt32("UserId")?.ToString() ?? "Anónimo";
            var rol = HttpContext.Session.GetString("UserRol") ?? "SinRol";
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "IP desconocida";

            _logger.LogWarning(
                ex,
                "[AUDITORÍA ARCHIVOS {Evento}] Usuario={UserId} Rol={Rol} IP={IP} Ruta=/uploads/{Ruta} RutaFisica={RutaFisica}",
                codigoEvento, userId, rol, ip, rutaSolicitada, rutaFisica ?? "N/A");

            try
            {
                var logsDir = Path.Combine(_env.ContentRootPath, "Logs");
                if (!Directory.Exists(logsDir))
                    Directory.CreateDirectory(logsDir);

                var logFile = Path.Combine(logsDir, "auditoria_documentos.log");
                var linea =
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | {codigoEvento} | Usuario={userId} | Rol={rol} | IP={ip} | Ruta=/uploads/{rutaSolicitada} | Detalle={ex.Message}{Environment.NewLine}";
                System.IO.File.AppendAllText(logFile, linea);
            }
            catch
            {
                // No interrumpir la respuesta si el disco de logs no está disponible
            }
        }
    }
}
