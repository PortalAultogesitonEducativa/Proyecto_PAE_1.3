using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using ProyectoPAE.Models;

namespace ProyectoPAE.Servicios
{
    /// <summary>
    /// Servicio centralizado de gestión documental y almacenamiento organizado en /uploads.
    /// Garantiza nombres no colisionables con consecutivos por categoría, persistencia
    /// en DOCUMENTO, DOCUMENTO_VERSION y DOCUMENTO_ETIQUETA con clasificación de datos críticos
    /// de menores de edad conforme al Art. 2.2.2.25.2.9 del Decreto 1074 de 2015.
    /// </summary>
    public class GestorDocumentalService
    {
        private readonly ApplicationDbContext _context;

        public const string ETIQUETA_CRITICA_MENOR = "Estado Crítico - Dato Menor de Edad (Dec. 1074/2015)";

        public GestorDocumentalService(ApplicationDbContext context)
        {
            _context = context;
        }

        /// <summary>
        /// Guarda un archivo físico en la subcarpeta correspondiente de /uploads con nomenclatura
        /// consecutiva única y lo registra en DOCUMENTO, DOCUMENTO_VERSION y DOCUMENTO_ETIQUETA.
        /// </summary>
        public async Task<(string RutaWeb, int IdDocumento, string NombreArchivoFinal)> GuardarArchivoConsecutivoAsync(
            IFormFile archivo,
            string categoria, // "actividades", "mejoras", "pqrs", "certificados", "extracurriculares", "documentos"
            int idUsuarioAutor,
            string titulo,
            string? descripcion = null,
            bool esCriticoMenor = false,
            string? etiquetaAdicional = null,
            int? idCurso = null,
            int? idMateria = null)
        {
            if (archivo == null || archivo.Length == 0)
                throw new ArgumentException("El archivo proporcionado está vacío o no es válido.");

            if (!ValidarCabeceraBinaria(archivo, out string errorSeguridad))
                throw new InvalidOperationException(errorSeguridad);

            _context.AsegurarEsquemaDocumentos();

            // 1. Normalizar categoría y determinar prefijo institucional
            categoria = (categoria ?? "documentos").ToLower().Trim();
            string prefijo = categoria switch
            {
                "actividades" => "ACT",
                "mejoras" => "MEJ",
                "pqrs" or "pqr" => "PQR",
                "certificados" or "certificado" => "CERT",
                "extracurriculares" or "extracurricular" => "EXT",
                _ => "DOC"
            };

            // 2. Asegurar existencia de la carpeta física
            var carpetaFisica = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", categoria);
            if (!Directory.Exists(carpetaFisica))
            {
                Directory.CreateDirectory(carpetaFisica);
            }

            // 3. Calcular número consecutivo único para esta categoría
            int maxConsecutivoCarpeta = 0;
            try
            {
                var archivosExistentes = Directory.GetFiles(carpetaFisica, $"{prefijo}_*.*");
                foreach (var f in archivosExistentes)
                {
                    var nombreSinRuta = Path.GetFileName(f);
                    var match = Regex.Match(nombreSinRuta, $@"^{prefijo}_(\d{{4,6}})_");
                    if (match.Success && int.TryParse(match.Groups[1].Value, out int num))
                    {
                        if (num > maxConsecutivoCarpeta) maxConsecutivoCarpeta = num;
                    }
                }
            }
            catch
            {
                // Fallback si no hay permisos de escaneo de carpeta
            }

            // Consultar también en la base de datos para no colisionar
            int maxConsecutivoBD = await _context.Documentos
                .Where(d => d.TipoDocumento == categoria)
                .CountAsync();

            int consecutivoFinal = Math.Max(maxConsecutivoCarpeta, maxConsecutivoBD) + 1;

            // 4. Limpiar nombre original del archivo
            string extension = Path.GetExtension(archivo.FileName).ToLowerInvariant();
            string nombreSinExt = Path.GetFileNameWithoutExtension(archivo.FileName);
            string nombreLimpio = Regex.Replace(nombreSinExt, @"[^a-zA-Z0-9_\-]", "_");
            if (nombreLimpio.Length > 40) nombreLimpio = nombreLimpio.Substring(0, 40);

            string nombreArchivoConsecutivo = $"{prefijo}_{consecutivoFinal:D5}_{nombreLimpio}{extension}";
            string rutaFisicaCompleta = Path.Combine(carpetaFisica, nombreArchivoConsecutivo);

            // 5. Guardar archivo en disco y calcular hash SHA-256
            using (var stream = new FileStream(rutaFisicaCompleta, FileMode.Create))
            {
                await archivo.CopyToAsync(stream);
            }
            string hashSha256 = await CalcularSha256ArchivoAsync(rutaFisicaCompleta);

            string rutaWeb = $"/uploads/{categoria}/{nombreArchivoConsecutivo}";

            // 6. Registrar en tabla DOCUMENTO
            var nuevoDocumento = new Documento
            {
                Titulo = string.IsNullOrWhiteSpace(titulo) ? nombreSinExt : titulo.Trim(),
                Descripcion = descripcion,
                TipoDocumento = categoria,
                EstadoDocumento = "Activo",
                Version = 1,
                FechaSubida = DateTime.Today,
                FechaActualizacion = DateTime.Today,
                IdUsuarioAutor = idUsuarioAutor,
                NombreArchivo = nombreArchivoConsecutivo,
                ArchivoUrl = rutaWeb,
                TipoMime = ObtenerTipoMime(archivo, extension),
                TamanoArchivo = archivo.Length,
                HashSha256 = hashSha256,
                EsPublico = false,
                IdCurso = idCurso,
                IdMateria = idMateria
            };

            _context.Documentos.Add(nuevoDocumento);
            await _context.SaveChangesAsync();

            // 7. Registrar en tabla DOCUMENTO_VERSION (Versión inicial 1)
            var versionInicial = new DocumentoVersion
            {
                IdDocumento = nuevoDocumento.IdDocumento,
                NumeroVersion = 1,
                ArchivoUrl = rutaWeb,
                NombreArchivo = nombreArchivoConsecutivo,
                FechaVersion = DateTime.Today,
                IdUsuario = idUsuarioAutor,
                HashSha256 = hashSha256,
                NotasVersion = "Carga inicial consecutiva"
            };
            _context.DocumentoVersiones.Add(versionInicial);

            // 8. Registrar etiqueta funcional en DOCUMENTO_ETIQUETA
            string etiquetaBase = !string.IsNullOrWhiteSpace(etiquetaAdicional) 
                ? etiquetaAdicional 
                : Capitalizar(categoria);

            _context.DocumentoEtiquetas.Add(new DocumentoEtiqueta
            {
                IdDocumento = nuevoDocumento.IdDocumento,
                Etiqueta = etiquetaBase.Length > 80 ? etiquetaBase.Substring(0, 80) : etiquetaBase
            });

            // 9. REQUISITO LEGAL: Si contiene datos de menores de edad (foto carnet, paz y salvo, etc.),
            // registrar la etiqueta obligatoria de "Estado Crítico" conforme al Dec. 1074/2015
            if (esCriticoMenor || EsNombreTipoCritico(etiquetaAdicional) || EsNombreTipoCritico(titulo))
            {
                _context.DocumentoEtiquetas.Add(new DocumentoEtiqueta
                {
                    IdDocumento = nuevoDocumento.IdDocumento,
                    Etiqueta = ETIQUETA_CRITICA_MENOR.Length > 80 
                        ? ETIQUETA_CRITICA_MENOR.Substring(0, 80) 
                        : ETIQUETA_CRITICA_MENOR
                });
            }

            await _context.SaveChangesAsync();

            return (rutaWeb, nuevoDocumento.IdDocumento, nombreArchivoConsecutivo);
        }

        /// <summary>
        /// Sobrecarga simplificada de GuardarArchivoAsync para controladores y servicios del sistema.
        /// </summary>
        public async Task<(string RutaRelativa, string NombreOriginal, int IdDocumento)> GuardarArchivoAsync(
            IFormFile archivo,
            string subcarpeta,
            int idUsuario,
            bool esCriticoMenor = false,
            string? tipoEtiqueta = null,
            string? titulo = null,
            int? idCurso = null,
            int? idMateria = null)
        {
            var res = await GuardarArchivoConsecutivoAsync(
                archivo: archivo,
                categoria: subcarpeta,
                idUsuarioAutor: idUsuario,
                titulo: titulo ?? archivo.FileName,
                descripcion: null,
                esCriticoMenor: esCriticoMenor,
                etiquetaAdicional: tipoEtiqueta,
                idCurso: idCurso,
                idMateria: idMateria
            );

            return (res.RutaWeb, archivo.FileName, res.IdDocumento);
        }

        /// <summary>
        /// Crea una nueva versión (NumeroVersion = max + 1) en DOCUMENTO_VERSION para un documento existente,
        /// calcula su hash SHA-256, guarda el nuevo binario en /uploads y conserva el archivo de la versión anterior para auditoría.
        /// </summary>
        public async Task<(string NuevaRutaWeb, int IdDocumento, string NuevoNombreArchivo, int NumeroVersion, string HashSha256)> ActualizarVersionDocumentoAsync(
            IFormFile archivo,
            string categoria,
            int idUsuarioAutor,
            string? rutaArchivoAnterior,
            string? titulo = null,
            string? notasVersion = null)
        {
            if (archivo == null || archivo.Length == 0)
                throw new ArgumentException("El archivo proporcionado está vacío o no es válido.");

            if (!ValidarCabeceraBinaria(archivo, out string errorSeguridad))
                throw new InvalidOperationException(errorSeguridad);

            _context.AsegurarEsquemaDocumentos();

            Documento? documentoExistente = null;
            if (!string.IsNullOrWhiteSpace(rutaArchivoAnterior))
            {
                documentoExistente = await _context.Documentos
                    .FirstOrDefaultAsync(d => d.ArchivoUrl == rutaArchivoAnterior);

                if (documentoExistente == null)
                {
                    var versionPrevia = await _context.DocumentoVersiones
                        .FirstOrDefaultAsync(v => v.ArchivoUrl == rutaArchivoAnterior);
                    if (versionPrevia != null)
                        documentoExistente = await _context.Documentos.FindAsync(versionPrevia.IdDocumento);
                }
            }

            // Si el documento no existía en la tabla DOCUMENTO, crear su registro inicial v1 y luego v2 si había ruta previa,
            // o iniciar como v1 si nunca tuvo archivo.
            if (documentoExistente == null)
            {
                var inicial = await GuardarArchivoConsecutivoAsync(
                    archivo: archivo,
                    categoria: categoria,
                    idUsuarioAutor: idUsuarioAutor,
                    titulo: titulo ?? archivo.FileName,
                    etiquetaAdicional: notasVersion);

                var docCreado = await _context.Documentos.FindAsync(inicial.IdDocumento);
                return (inicial.RutaWeb, inicial.IdDocumento, inicial.NombreArchivoFinal, docCreado?.Version ?? 1, docCreado?.HashSha256 ?? string.Empty);
            }

            categoria = (categoria ?? documentoExistente.TipoDocumento ?? "documentos").ToLower().Trim();
            string prefijo = categoria switch
            {
                "actividades" => "ACT",
                "mejoras" => "MEJ",
                "pqrs" or "pqr" => "PQR",
                "certificados" or "certificado" => "CERT",
                "extracurriculares" or "extracurricular" => "EXT",
                _ => "DOC"
            };

            var carpetaFisica = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", categoria);
            if (!Directory.Exists(carpetaFisica))
                Directory.CreateDirectory(carpetaFisica);

            int maxVersion = await _context.DocumentoVersiones
                .Where(v => v.IdDocumento == documentoExistente.IdDocumento)
                .Select(v => (int?)v.NumeroVersion)
                .MaxAsync() ?? documentoExistente.Version;

            int nuevaVersionNumero = Math.Max(maxVersion, documentoExistente.Version) + 1;

            string extension = Path.GetExtension(archivo.FileName).ToLowerInvariant();
            string nombreSinExt = Path.GetFileNameWithoutExtension(archivo.FileName);
            string nombreLimpio = Regex.Replace(nombreSinExt, @"[^a-zA-Z0-9_\-]", "_");
            if (nombreLimpio.Length > 40) nombreLimpio = nombreLimpio.Substring(0, 40);

            string nuevoNombreArchivo = $"{prefijo}_{documentoExistente.IdDocumento:D5}_v{nuevaVersionNumero}_{nombreLimpio}{extension}";
            string nuevaRutaFisica = Path.Combine(carpetaFisica, nuevoNombreArchivo);

            // Guardar el nuevo binario SIN eliminar los archivos de versiones anteriores (auditoría)
            using (var stream = new FileStream(nuevaRutaFisica, FileMode.Create))
            {
                await archivo.CopyToAsync(stream);
            }

            string nuevoHash = await CalcularSha256ArchivoAsync(nuevaRutaFisica);
            string nuevaRutaWeb = $"/uploads/{categoria}/{nuevoNombreArchivo}";

            var nuevaVersion = new DocumentoVersion
            {
                IdDocumento = documentoExistente.IdDocumento,
                NumeroVersion = nuevaVersionNumero,
                ArchivoUrl = nuevaRutaWeb,
                NombreArchivo = nuevoNombreArchivo,
                FechaVersion = DateTime.Today,
                IdUsuario = idUsuarioAutor,
                HashSha256 = nuevoHash,
                NotasVersion = string.IsNullOrWhiteSpace(notasVersion)
                    ? $"Actualización a versión {nuevaVersionNumero}"
                    : notasVersion.Trim()
            };
            _context.DocumentoVersiones.Add(nuevaVersion);

            documentoExistente.Version = nuevaVersionNumero;
            documentoExistente.ArchivoUrl = nuevaRutaWeb;
            documentoExistente.NombreArchivo = nuevoNombreArchivo;
            documentoExistente.TipoMime = ObtenerTipoMime(archivo, extension);
            documentoExistente.TamanoArchivo = archivo.Length;
            documentoExistente.HashSha256 = nuevoHash;
            documentoExistente.FechaActualizacion = DateTime.Today;
            if (!string.IsNullOrWhiteSpace(titulo))
                documentoExistente.Titulo = titulo.Trim();

            await _context.SaveChangesAsync();

            return (nuevaRutaWeb, documentoExistente.IdDocumento, nuevoNombreArchivo, nuevaVersionNumero, nuevoHash);
        }

        private static async Task<string> CalcularSha256ArchivoAsync(string rutaFisica)
        {
            using var sha256 = SHA256.Create();
            await using var stream = File.OpenRead(rutaFisica);
            byte[] hashBytes = await sha256.ComputeHashAsync(stream);
            return Convert.ToHexString(hashBytes).ToLowerInvariant();
        }

        /// <summary>
        /// Crea o actualiza una versión en DOCUMENTO_VERSION a partir de un archivo binario generado en memoria (ej. PDF de certificado),
        /// calcula su hash SHA-256, guarda el binario en /uploads y conserva todas las versiones anteriores para auditoría.
        /// </summary>
        public async Task<(string NuevaRutaWeb, int IdDocumento, string NuevoNombreArchivo, int NumeroVersion, string HashSha256)> ActualizarVersionBytesAsync(
            byte[] contenidoBytes,
            string nombreArchivoBase,
            string tipoMime,
            string categoria,
            int idUsuarioAutor,
            string? rutaArchivoAnterior,
            string? titulo = null,
            string? notasVersion = null)
        {
            if (contenidoBytes == null || contenidoBytes.Length == 0)
                throw new ArgumentException("El contenido generado del documento está vacío.");

            _context.AsegurarEsquemaDocumentos();

            Documento? documentoExistente = null;
            if (!string.IsNullOrWhiteSpace(rutaArchivoAnterior))
            {
                documentoExistente = await _context.Documentos
                    .FirstOrDefaultAsync(d => d.ArchivoUrl == rutaArchivoAnterior);

                if (documentoExistente == null)
                {
                    var versionPrevia = await _context.DocumentoVersiones
                        .FirstOrDefaultAsync(v => v.ArchivoUrl == rutaArchivoAnterior);
                    if (versionPrevia != null)
                        documentoExistente = await _context.Documentos.FindAsync(versionPrevia.IdDocumento);
                }
            }

            categoria = (categoria ?? "certificados").ToLower().Trim();
            string prefijo = categoria switch
            {
                "actividades" => "ACT",
                "mejoras" => "MEJ",
                "pqrs" or "pqr" => "PQR",
                "certificados" or "certificado" => "CERT",
                "extracurriculares" or "extracurricular" => "EXT",
                _ => "DOC"
            };

            var carpetaFisica = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", categoria);
            if (!Directory.Exists(carpetaFisica))
                Directory.CreateDirectory(carpetaFisica);

            string extension = Path.GetExtension(nombreArchivoBase).ToLowerInvariant();
            if (string.IsNullOrEmpty(extension)) extension = ".pdf";
            string nombreSinExt = Path.GetFileNameWithoutExtension(nombreArchivoBase);
            string nombreLimpio = Regex.Replace(nombreSinExt, @"[^a-zA-Z0-9_\-]", "_");
            if (nombreLimpio.Length > 40) nombreLimpio = nombreLimpio.Substring(0, 40);

            string nuevoHash = Convert.ToHexString(SHA256.HashData(contenidoBytes)).ToLowerInvariant();

            if (documentoExistente == null)
            {
                int maxBD = await _context.Documentos.Where(d => d.TipoDocumento == categoria).CountAsync();
                int consecutivo = maxBD + 1;
                string nombreArchivoV1 = $"{prefijo}_{consecutivo:D5}_v1_{nombreLimpio}{extension}";
                string rutaFisicaV1 = Path.Combine(carpetaFisica, nombreArchivoV1);
                await File.WriteAllBytesAsync(rutaFisicaV1, contenidoBytes);
                string rutaWebV1 = $"/uploads/{categoria}/{nombreArchivoV1}";

                var nuevoDoc = new Documento
                {
                    Titulo = string.IsNullOrWhiteSpace(titulo) ? nombreSinExt : titulo.Trim(),
                    TipoDocumento = categoria,
                    EstadoDocumento = "Activo",
                    Version = 1,
                    FechaSubida = DateTime.Today,
                    FechaActualizacion = DateTime.Today,
                    IdUsuarioAutor = idUsuarioAutor,
                    NombreArchivo = nombreArchivoV1,
                    ArchivoUrl = rutaWebV1,
                    TipoMime = tipoMime,
                    TamanoArchivo = contenidoBytes.Length,
                    HashSha256 = nuevoHash,
                    EsPublico = false
                };
                _context.Documentos.Add(nuevoDoc);
                await _context.SaveChangesAsync();

                _context.DocumentoVersiones.Add(new DocumentoVersion
                {
                    IdDocumento = nuevoDoc.IdDocumento,
                    NumeroVersion = 1,
                    ArchivoUrl = rutaWebV1,
                    NombreArchivo = nombreArchivoV1,
                    FechaVersion = DateTime.Today,
                    IdUsuario = idUsuarioAutor,
                    HashSha256 = nuevoHash,
                    NotasVersion = string.IsNullOrWhiteSpace(notasVersion) ? "Generación inicial v1" : notasVersion.Trim()
                });
                _context.DocumentoEtiquetas.Add(new DocumentoEtiqueta
                {
                    IdDocumento = nuevoDoc.IdDocumento,
                    Etiqueta = Capitalizar(categoria)
                });
                await _context.SaveChangesAsync();

                return (rutaWebV1, nuevoDoc.IdDocumento, nombreArchivoV1, 1, nuevoHash);
            }

            int maxVersion = await _context.DocumentoVersiones
                .Where(v => v.IdDocumento == documentoExistente.IdDocumento)
                .Select(v => (int?)v.NumeroVersion)
                .MaxAsync() ?? documentoExistente.Version;

            int nuevaVersionNumero = Math.Max(maxVersion, documentoExistente.Version) + 1;
            string nuevoNombreArchivo = $"{prefijo}_{documentoExistente.IdDocumento:D5}_v{nuevaVersionNumero}_{nombreLimpio}{extension}";
            string nuevaRutaFisica = Path.Combine(carpetaFisica, nuevoNombreArchivo);

            // Conservar todas las versiones previas en /uploads y guardar la nueva
            await File.WriteAllBytesAsync(nuevaRutaFisica, contenidoBytes);
            string nuevaRutaWeb = $"/uploads/{categoria}/{nuevoNombreArchivo}";

            _context.DocumentoVersiones.Add(new DocumentoVersion
            {
                IdDocumento = documentoExistente.IdDocumento,
                NumeroVersion = nuevaVersionNumero,
                ArchivoUrl = nuevaRutaWeb,
                NombreArchivo = nuevoNombreArchivo,
                FechaVersion = DateTime.Today,
                IdUsuario = idUsuarioAutor,
                HashSha256 = nuevoHash,
                NotasVersion = string.IsNullOrWhiteSpace(notasVersion)
                    ? $"Actualización generada por el sistema (v{nuevaVersionNumero})"
                    : notasVersion.Trim()
            });

            documentoExistente.Version = nuevaVersionNumero;
            documentoExistente.ArchivoUrl = nuevaRutaWeb;
            documentoExistente.NombreArchivo = nuevoNombreArchivo;
            documentoExistente.TipoMime = tipoMime;
            documentoExistente.TamanoArchivo = contenidoBytes.Length;
            documentoExistente.HashSha256 = nuevoHash;
            documentoExistente.FechaActualizacion = DateTime.Today;
            if (!string.IsNullOrWhiteSpace(titulo))
                documentoExistente.Titulo = titulo.Trim();

            await _context.SaveChangesAsync();

            return (nuevaRutaWeb, documentoExistente.IdDocumento, nuevoNombreArchivo, nuevaVersionNumero, nuevoHash);
        }

        /// <summary>
        /// Comprueba si un documento posee la etiqueta de Estado Crítico de Menor de Edad
        /// para exigir la ventana de aceptación conforme al Art. 2.2.2.25.2.9 del Decreto 1074 de 2015.
        /// </summary>
        public async Task<bool> EsDocumentoCriticoMenorAsync(int idDocumento)
        {
            _context.AsegurarEsquemaDocumentos();
            return await _context.DocumentoEtiquetas
                .AnyAsync(e => e.IdDocumento == idDocumento && e.Etiqueta.Contains("Estado Crítico"));
        }

        private static bool EsNombreTipoCritico(string? texto)
        {
            if (string.IsNullOrWhiteSpace(texto)) return false;
            var t = texto.ToLowerInvariant();
            return t.Contains("foto") || 
                   t.Contains("carnet") || 
                   t.Contains("paz y salvo") || 
                   t.Contains("médic") || 
                   t.Contains("medic") || 
                   t.Contains("psicol") || 
                   t.Contains("observad") ||
                   t.Contains("menor");
        }

        private static string Capitalizar(string str)
        {
            if (string.IsNullOrWhiteSpace(str)) return str;
            return char.ToUpper(str[0]) + str.Substring(1);
        }

        private static string ObtenerTipoMime(IFormFile archivo, string extension)
        {
            if (!string.IsNullOrWhiteSpace(archivo.ContentType))
            {
                var mime = archivo.ContentType.Trim();
                return mime.Length > 120 ? mime.Substring(0, 120) : mime;
            }

            return (extension ?? string.Empty).ToLowerInvariant() switch
            {
                ".pdf" => "application/pdf",
                ".doc" => "application/msword",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                ".xls" => "application/vnd.ms-excel",
                ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".ppt" => "application/vnd.ms-powerpoint",
                ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                ".zip" => "application/zip",
                ".rar" => "application/vnd.rar",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                _ => "application/octet-stream"
            };
        }

        /// <summary>
        /// Valida que las cabeceras binarias reales (magic bytes) del archivo coincidan con su extensión
        /// y bloquea ejecutables o scripts disfrazados (ej. MZ 4D 5A renombrado a .pdf).
        /// </summary>
        public static bool ValidarCabeceraBinaria(IFormFile archivo, out string mensajeError)
        {
            mensajeError = string.Empty;
            if (archivo == null || archivo.Length == 0)
            {
                mensajeError = "El archivo está vacío o no es válido.";
                return false;
            }

            var extension = Path.GetExtension(archivo.FileName).ToLowerInvariant();
            if (string.IsNullOrEmpty(extension))
            {
                mensajeError = "El archivo debe tener una extensión válida.";
                return false;
            }

            byte[] header = new byte[16];
            int leidos;
            using (var stream = archivo.OpenReadStream())
            {
                leidos = stream.Read(header, 0, header.Length);
            }

            if (leidos < 3)
            {
                mensajeError = "Archivo rechazado por seguridad: el archivo es demasiado pequeño o está corrupto.";
                return false;
            }

            // 1. Bloquear explícitamente ejecutables y scripts sin importar la extensión
            bool esEjecutableWindows = header[0] == 0x4D && header[1] == 0x5A; // MZ (4D 5A)
            bool esElf = leidos >= 4 && header[0] == 0x7F && header[1] == 0x45 && header[2] == 0x4C && header[3] == 0x46; // \x7FELF
            bool esShebang = header[0] == 0x23 && header[1] == 0x21; // #!
            if (esEjecutableWindows || esElf || esShebang)
            {
                mensajeError = "Archivo rechazado por seguridad: se detectó un ejecutable o script malicioso disfrazado.";
                return false;
            }

            static bool EmpiezaCon(byte[] data, int count, params byte[] firma)
            {
                if (count < firma.Length) return false;
                for (int i = 0; i < firma.Length; i++)
                {
                    if (data[i] != firma[i]) return false;
                }
                return true;
            }

            // 2. Verificar que los magic bytes coincidan estrictamente con la extensión declarada
            bool valido = extension switch
            {
                ".pdf" => EmpiezaCon(header, leidos, 0x25, 0x50, 0x44, 0x46, 0x2D), // %PDF-
                ".png" => EmpiezaCon(header, leidos, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A),
                ".jpg" or ".jpeg" => EmpiezaCon(header, leidos, 0xFF, 0xD8, 0xFF),
                ".doc" or ".xls" or ".ppt" => EmpiezaCon(header, leidos, 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1),
                ".docx" or ".xlsx" or ".pptx" or ".zip" =>
                    EmpiezaCon(header, leidos, 0x50, 0x4B, 0x03, 0x04) ||
                    EmpiezaCon(header, leidos, 0x50, 0x4B, 0x05, 0x06) ||
                    EmpiezaCon(header, leidos, 0x50, 0x4B, 0x07, 0x08),
                ".rar" =>
                    EmpiezaCon(header, leidos, 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00) ||
                    EmpiezaCon(header, leidos, 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00),
                _ => false
            };

            if (!valido)
            {
                mensajeError = $"Archivo rechazado por seguridad: el contenido binario no corresponde a un archivo '{extension}' válido.";
                return false;
            }

            return true;
        }
    }
}
