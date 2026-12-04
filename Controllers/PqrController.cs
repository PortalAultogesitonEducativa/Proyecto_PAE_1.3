using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProyectoPAE.Models;
using ProyectoPAE.Servicios;
using Rotativa.AspNetCore;

namespace ProyectoPAE.Controllers
{
    [RequierePermiso(Permisos.ParticiparPQR)]
    public class PqrController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly GestorDocumentalService _gestorDocumental;

        public PqrController(ApplicationDbContext context, GestorDocumentalService gestorDocumental)
        {
            _context = context;
            _gestorDocumental = gestorDocumental;
        }

        // GET: /Pqr o /Pqr/Index
        public async Task<IActionResult> Index(string? busqueda, string? tipo, string? estado)
        {
            int? userId = HttpContext.Session.GetInt32("UserId");
            string rol = Permisos.RolActual(HttpContext);
            bool esAdmin = (rol == "admin");
            bool esGestor = esAdmin; // Únicamente el Administrador gestiona y tiene acceso administrativo global

            if (!esGestor && !userId.HasValue)
            {
                TempData["Error"] = "Su sesión no es válida. Por favor ingrese de nuevo.";
                return RedirectToAction("Index", "Login");
            }

            var query = ConstruirQueryFiltrada(busqueda, tipo, estado, userId, esGestor);

            var lista = await query
                .OrderByDescending(p => p.FechaRegistro)
                .ToListAsync();

            ViewBag.Busqueda = busqueda ?? "";
            ViewBag.Tipo = tipo ?? "todos";
            ViewBag.Estado = estado ?? "todos";
            ViewBag.EsGestor = esGestor;
            ViewBag.EsAdmin = esAdmin;
            ViewBag.RolActual = rol;

            // Únicamente el Administrador puede ver las estadísticas de las PQR
            if (esAdmin)
            {
                ViewBag.Total = lista.Count;
                ViewBag.TotalRecibidas = lista.Count(p => p.Estado == "Recibida");
                ViewBag.TotalEnRevision = lista.Count(p => p.Estado == "En revisión");
                ViewBag.TotalRespondidas = lista.Count(p => p.Estado == "Respondida");
                ViewBag.TotalCerradas = lista.Count(p => p.Estado == "Cerrada");
            }

            return View(lista);
        }

        // GET: /Pqr/ExportarPdf
        [HttpGet]
        public async Task<IActionResult> ExportarPdf(string? busqueda, string? tipo, string? estado)
        {
            int? userId = HttpContext.Session.GetInt32("UserId");
            string rol = Permisos.RolActual(HttpContext);
            bool esAdmin = (rol == "admin");
            bool esGestor = esAdmin;

            if (!esGestor && !userId.HasValue)
            {
                TempData["Error"] = "Su sesión no es válida. Por favor ingrese de nuevo.";
                return RedirectToAction("Index", "Login");
            }

            var query = ConstruirQueryFiltrada(busqueda, tipo, estado, userId, esGestor);
            var lista = await query
                .OrderByDescending(p => p.FechaRegistro)
                .ToListAsync();

            var fechaOficial = await ObtenerFechaOficialServidorAsync();
            ViewBag.Busqueda = busqueda ?? "";
            ViewBag.Tipo = string.IsNullOrWhiteSpace(tipo) ? "todos" : tipo;
            ViewBag.Estado = string.IsNullOrWhiteSpace(estado) ? "todos" : estado;
            ViewBag.EsGestor = esGestor;
            ViewBag.FechaGeneracion = fechaOficial;

            string sufijoTipo = (!string.IsNullOrWhiteSpace(tipo) && !tipo.Equals("todos", StringComparison.OrdinalIgnoreCase))
                ? "_" + tipo.Trim().Replace(" ", "_")
                : "";
            string sufijoEstado = (!string.IsNullOrWhiteSpace(estado) && !estado.Equals("todos", StringComparison.OrdinalIgnoreCase))
                ? "_" + estado.Trim().Replace(" ", "_")
                : "";
            string sufijo = (string.IsNullOrEmpty(sufijoTipo) && string.IsNullOrEmpty(sufijoEstado))
                ? "_Todas"
                : sufijoTipo + sufijoEstado;

            return new ViewAsPdf("ReportePdf", lista)
            {
                FileName = $"Reporte_PQR{sufijo}_{fechaOficial:yyyyMMdd_HHmm}.pdf",
                PageSize = Rotativa.AspNetCore.Options.Size.Letter,
                PageOrientation = Rotativa.AspNetCore.Options.Orientation.Landscape,
                PageMargins = new Rotativa.AspNetCore.Options.Margins(12, 10, 12, 10),
                CustomSwitches = "--enable-local-file-access"
            };
        }

        private IQueryable<Pqr> ConstruirQueryFiltrada(string? busqueda, string? tipo, string? estado, int? userId, bool esGestor)
        {
            var query = _context.PQRs.Where(p => p.Activo).AsQueryable();

            if (!esGestor && userId.HasValue)
            {
                query = query.Where(p => p.IdUsuario == userId.Value);
            }

            if (!string.IsNullOrWhiteSpace(busqueda))
            {
                var b = busqueda.Trim().ToLower();
                query = query.Where(p => p.CodigoRadicado.ToLower().Contains(b) ||
                                         p.Asunto.ToLower().Contains(b) ||
                                         p.Descripcion.ToLower().Contains(b) ||
                                         (esGestor && p.NombreUsuario.ToLower().Contains(b)));
            }

            if (!string.IsNullOrWhiteSpace(tipo) && tipo.ToLower() != "todos")
            {
                query = query.Where(p => p.Tipo.ToLower() == tipo.ToLower());
            }

            if (!string.IsNullOrWhiteSpace(estado) && estado.ToLower() != "todos")
            {
                query = query.Where(p => p.Estado.ToLower() == estado.ToLower());
            }

            return query;
        }

        // GET: /Pqr/Detalle/5
        public async Task<IActionResult> Detalle(int id)
        {
            var pqr = await _context.PQRs.FirstOrDefaultAsync(p => p.IdPqr == id && p.Activo);
            if (pqr == null)
            {
                TempData["Error"] = "La solicitud solicitada no fue encontrada.";
                return RedirectToAction(nameof(Index));
            }

            int? userId = HttpContext.Session.GetInt32("UserId");
            bool esGestor = Permisos.TienePermiso(HttpContext, Permisos.GestionarPQR);

            // Validación de permisos de privacidad
            if (!esGestor && pqr.IdUsuario != userId)
            {
                TempData["Error"] = "No tienes autorización para consultar esta solicitud privada.";
                return RedirectToAction(nameof(Index));
            }

            ViewBag.EsGestor = esGestor;

            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
            {
                return Json(new
                {
                    success = true,
                    pqr = new
                    {
                        pqr.IdPqr,
                        pqr.CodigoRadicado,
                        pqr.Tipo,
                        pqr.Asunto,
                        pqr.Descripcion,
                        FechaRegistro = pqr.FechaRegistro.ToString("dd/MM/yyyy HH:mm"),
                        pqr.Estado,
                        pqr.NombreUsuario,
                        pqr.RolUsuario,
                        pqr.Respuesta,
                        FechaRespuesta = pqr.FechaRespuesta?.ToString("dd/MM/yyyy HH:mm"),
                        pqr.RespondidoPor,
                        diasHabilesPlazo = pqr.DiasHabilesPlazo,
                        fechaLimite = pqr.FechaLimiteRespuesta.ToString("dd/MM/yyyy"),
                        diasHabilesRestantes = pqr.DiasHabilesRestantes,
                        estadoSla = pqr.EstadoSla,
                        badgeClaseSla = pqr.BadgeClaseSla,
                        archivoAdjunto = pqr.ArchivoAdjunto,
                        nombreArchivoOriginal = pqr.NombreArchivoOriginal
                    }
                });
            }

            return View(pqr);
        }

        /// <summary>
        /// Obtiene la fecha y hora oficial del sistema garantizando independencia absoluta del reloj del ordenador cliente.
        /// Consulta directamente el motor de base de datos SQL Server (GETDATE()); en caso de contingencia
        /// toma la hora legal de la República de Colombia (UTC-5 / SA Pacific Standard Time).
        /// </summary>
        private async Task<DateTime> ObtenerFechaOficialServidorAsync()
        {
            try
            {
                using var cmd = _context.Database.GetDbConnection().CreateCommand();
                cmd.CommandText = "SELECT GETDATE()";
                if (cmd.Connection.State != System.Data.ConnectionState.Open)
                    await cmd.Connection.OpenAsync();
                var res = await cmd.ExecuteScalarAsync();
                if (res is DateTime dt) return dt;
            }
            catch
            {
                // Fallback seguro a conversión de hora oficial UTC-5
            }

            try
            {
                var zonaColombia = TimeZoneInfo.FindSystemTimeZoneById("SA Pacific Standard Time");
                return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zonaColombia);
            }
            catch
            {
                return DateTime.UtcNow.AddHours(-5);
            }
        }

        // GET: /Pqr/Crear
        public IActionResult Crear()
        {
            return View(new PqrCrearViewModel());
        }

        // POST: /Pqr/Crear
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Crear(PqrCrearViewModel modelo)
        {
            int? userId = HttpContext.Session.GetInt32("UserId");
            string nombreUsuario = HttpContext.Session.GetString("NombreUsuario") ?? "Usuario PAE";
            string rolUsuario = Permisos.RolActual(HttpContext);

            if (!userId.HasValue)
            {
                TempData["Error"] = "Su sesión ha expirado. Por favor ingrese de nuevo.";
                return RedirectToAction("Index", "Login");
            }

            if (!ModelState.IsValid)
            {
                TempData["Error"] = "Por favor verifique los campos del formulario e intente nuevamente.";
                return View(modelo);
            }

            try
            {
                // Validación y procesamiento de archivo de evidencia (máximo 5 MB y formatos permitidos)
                string? rutaAdjunto = null;
                string? nombreOriginalAdjunto = null;

                if (modelo.ArchivoEvidencia != null && modelo.ArchivoEvidencia.Length > 0)
                {
                    if (modelo.ArchivoEvidencia.Length > 5 * 1024 * 1024)
                    {
                        TempData["Error"] = "El archivo de evidencia supera el tamaño máximo permitido de 5 MB.";
                        return View(modelo);
                    }

                    var extPermitidas = new[] { ".pdf", ".docx", ".doc", ".xlsx", ".xls", ".pptx", ".ppt", ".jpg", ".jpeg", ".png" };
                    var ext = System.IO.Path.GetExtension(modelo.ArchivoEvidencia.FileName).ToLowerInvariant();
                    if (!extPermitidas.Contains(ext))
                    {
                        TempData["Error"] = "Formato de archivo no permitido. Solo se admiten archivos PDF, Word, Excel, PowerPoint o imágenes (JPG, PNG).";
                        return View(modelo);
                    }

                    // Guardar mediante GestorDocumentalService en wwwroot/uploads/pqrs/ con consecutivo PQR_0000X y persistencia en DOCUMENTO
                    var docResultado = await _gestorDocumental.GuardarArchivoAsync(
                        archivo: modelo.ArchivoEvidencia,
                        subcarpeta: "pqrs",
                        idUsuario: userId.Value,
                        esCriticoMenor: false,
                        tipoEtiqueta: "Evidencia PQR"
                    );

                    rutaAdjunto = docResultado.RutaRelativa;
                    nombreOriginalAdjunto = docResultado.NombreOriginal;
                }

                // Obtener datos del usuario para asignar correo
                var usuario = await _context.Usuarios.FindAsync(userId.Value);
                string? correo = usuario?.CORREO_ELECTRONICO;

                // 1. Obtener fecha y hora oficial infalsificable del servidor / BD (independiente del reloj local de la PC)
                DateTime fechaOficialServidor = await ObtenerFechaOficialServidorAsync();
                int anioOficial = fechaOficialServidor.Year;

                // 2. Generar radicado único y correlativo según el año oficial del servidor
                int correlativo = await _context.PQRs.CountAsync(p => p.FechaRegistro.Year == anioOficial) + 1;
                string radicado = $"PQR-{anioOficial}-{correlativo:D4}";

                // Evitar colisión accidental de radicado
                while (await _context.PQRs.AnyAsync(p => p.CodigoRadicado == radicado))
                {
                    correlativo++;
                    radicado = $"PQR-{anioOficial}-{correlativo:D4}";
                }

                var pqr = new Pqr
                {
                    CodigoRadicado = radicado,
                    IdUsuario = userId.Value,
                    NombreUsuario = !string.IsNullOrWhiteSpace(usuario?.NOMBRES) ? $"{usuario.NOMBRES} {usuario.APELLIDOS}".Trim() : nombreUsuario,
                    CorreoUsuario = correo,
                    RolUsuario = rolUsuario,
                    Tipo = modelo.Tipo,
                    Asunto = modelo.Asunto.Trim(),
                    Descripcion = modelo.Descripcion.Trim(),
                    ArchivoAdjunto = rutaAdjunto,
                    NombreArchivoOriginal = nombreOriginalAdjunto,
                    FechaRegistro = fechaOficialServidor, // Estampa inmutable provista por SQL Server (UTC-5)
                    Estado = "Recibida",
                    Activo = true
                };

                _context.PQRs.Add(pqr);
                await _context.SaveChangesAsync();

                TempData["Exito"] = $"Su solicitud fue radicada con éxito con el código {pqr.CodigoRadicado}. Término de respuesta legal: {pqr.DiasHabilesPlazo} días hábiles (Fecha límite estimada: {pqr.FechaLimiteRespuesta:dd/MM/yyyy}).";
                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                // Registro interno sin exponer datos técnicos al usuario
                System.Diagnostics.Debug.WriteLine($"[Error Pqr/Crear]: {ex.Message}");
                TempData["Error"] = "No fue posible registrar la solicitud en este momento. Inténtelo nuevamente.";
                return View(modelo);
            }
        }

        // POST: /Pqr/Responder
        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequierePermiso(Permisos.GestionarPQR)]
        public async Task<IActionResult> Responder(PqrResponderViewModel modelo)
        {
            if (!ModelState.IsValid)
            {
                TempData["Error"] = "La respuesta no cumple con los requisitos mínimos de validación.";
                return RedirectToAction(nameof(Index));
            }

            var pqr = await _context.PQRs.FirstOrDefaultAsync(p => p.IdPqr == modelo.IdPqr && p.Activo);
            if (pqr == null)
            {
                TempData["Error"] = "La solicitud que intenta responder no existe.";
                return RedirectToAction(nameof(Index));
            }

            try
            {
                string respondidoPor = HttpContext.Session.GetString("NombreUsuario") ?? "Administración PAE";
                pqr.Respuesta = modelo.Respuesta.Trim();
                pqr.Estado = string.IsNullOrWhiteSpace(modelo.Estado) ? "Respondida" : modelo.Estado;
                pqr.FechaRespuesta = await ObtenerFechaOficialServidorAsync(); // Estampa oficial del servidor
                pqr.RespondidoPor = respondidoPor;

                await _context.SaveChangesAsync();

                TempData["Exito"] = $"La respuesta a la solicitud {pqr.CodigoRadicado} fue registrada correctamente.";
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Error Pqr/Responder]: {ex.Message}");
                TempData["Error"] = "Ocurrió un error al guardar la respuesta. Inténtelo más tarde.";
            }

            return RedirectToAction(nameof(Index));
        }

        // POST: /Pqr/CambiarEstado
        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequierePermiso(Permisos.GestionarPQR)]
        public async Task<IActionResult> CambiarEstado(PqrCambiarEstadoViewModel modelo)
        {
            var pqr = await _context.PQRs.FirstOrDefaultAsync(p => p.IdPqr == modelo.IdPqr && p.Activo);
            if (pqr == null)
            {
                return Json(new { success = false, message = "La solicitud no fue encontrada." });
            }

            var estadosValidos = new[] { "Recibida", "En revisión", "Respondida", "Cerrada" };
            if (!estadosValidos.Contains(modelo.Estado))
            {
                return Json(new { success = false, message = "El estado indicado no es válido." });
            }

            pqr.Estado = modelo.Estado;
            await _context.SaveChangesAsync();

            return Json(new { success = true, message = $"El estado se actualizó a '{modelo.Estado}' correctamente." });
        }
    }
}
