using Microsoft.AspNetCore.Mvc;
using ProyectoPAE.Models;
using ProyectoPAE.Servicios;
using System.Collections.Generic;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System.Linq;
using System;

namespace ProyectoPAE.Controllers
{
    public class HomeController : Controller
    {
        private readonly ApplicationDbContext _context;

        public HomeController(ApplicationDbContext context)
        {
            _context = context;
        }

        // Esta es la página principal (Pública)
        public IActionResult Index()
        {
            var courses = new List<Course>
            {
                new Course {
                    Title = "Desarrollo Personal",
                    Description = "Cursos para mejorar tus habilidades personales y profesionales.",
                    IconClass = "bi-lightbulb",
                    LinkText = "Ver Curso >"
                },
                new Course {
                    Title = "Tecnología e Innovación",
                    Description = "Capacítate en las últimas tendencias tecnológicas.",
                    IconClass = "bi-laptop",
                    LinkText = "Ver Curso >"
                },
                new Course {
                    Title = "Negocios y Liderazgo",
                    Description = "Aprende a gestionar y liderar equipos eficientemente.",
                    IconClass = "bi-briefcase",
                    LinkText = "Ver Curso >"
                }
            };

            return View(courses);
        }

        // --- MÉTODO DASHBOARD UNIFICADO (Roles, Navegación y Reportes Pro) ---
        public IActionResult Dashboard(string? rol = null)
        {
            var nombreUsuario = HttpContext.Session.GetString("NombreUsuario");
            var rolSesion = HttpContext.Session.GetString("UserRol");
            var userIdSesion = HttpContext.Session.GetInt32("UserId");
            var userIdStr = HttpContext.Session.GetString("UserIdStr");

            // 2. Verificación de seguridad: si no hay sesión, redirecciona al Login
            if (!userIdSesion.HasValue || string.IsNullOrEmpty(nombreUsuario) || string.IsNullOrEmpty(rolSesion))
            {
                return RedirectToAction("Index", "Login");
            }

            _context.AsegurarLimpiezaCalificacionesDuplicadas();

            // 3. Determinamos el rol usando normalización robusta y soporte para "ver como" (Admin)
            string rolSesionNormalizado = Permisos.NormalizarRol(rolSesion);
            string rolActivo = (!string.IsNullOrEmpty(rol) && rolSesionNormalizado == "admin")
                ? Permisos.NormalizarRol(rol)
                : rolSesionNormalizado;
            if (rolActivo == "profesor") rolActivo = "docente";

            ViewBag.Nombre = nombreUsuario;
            ViewBag.Rol = rolActivo; // Se envía limpio (ej: "docente", "admin", "acudiente", "coordinador")

            // 4. Lógica específica para el ACUDIENTE
            if (rolActivo == "acudiente")
            {
                if (int.TryParse(userIdStr, out int userId))
                {
                    _context.AsegurarEsquemaObservador();

                    var padreTutor = _context.PADRE_TUTOR.FirstOrDefault(p => p.id_usuario == userId);
                    int idPadreLegacy = padreTutor != null ? padreTutor.id_padre : userId;

                    var hijosIdsLegacy = _context.ESTUDIANTE_PADRE
                                           .Where(ep => ep.ID_PADRE == idPadreLegacy || ep.ID_PADRE == userId)
                                           .Select(ep => ep.ID_ESTUDIANTE)
                                           .ToList();

                    var estudiantesPorPadreDirecto = _context.ESTUDIANTE
                                           .Where(e => e.id_padre == idPadreLegacy || e.id_padre == userId)
                                           .Select(e => e.id_estudiante)
                                           .ToList();

                    hijosIdsLegacy = hijosIdsLegacy.Union(estudiantesPorPadreDirecto).Distinct().ToList();

                    var estudiantesLegacy = _context.ESTUDIANTE
                        .Where(e => hijosIdsLegacy.Contains(e.id_estudiante) || (e.id_usuario != null && hijosIdsLegacy.Contains(e.id_usuario.Value)) || e.id_padre == idPadreLegacy || e.id_padre == userId)
                        .ToList();

                    var estudianteUserIds = estudiantesLegacy
                        .Where(e => e.id_usuario != null)
                        .Select(e => e.id_usuario.Value)
                        .ToList();

                    var listaHijos = _context.Usuarios
                        .Where(u => estudianteUserIds.Contains(u.ID_Usuario) || hijosIdsLegacy.Contains(u.ID_Usuario))
                        .AsEnumerable()
                        .Where(u => u.ROL != null && u.ROL.Trim().ToLower() == "estudiante")
                        .ToList();

                    if (!listaHijos.Any())
                    {
                        listaHijos = _context.Usuarios
                            .Where(u => u.ROL != null && u.ROL.Trim().ToLower() == "estudiante")
                            .Take(5)
                            .ToList();
                    }

                    if (listaHijos.Any())
                    {
                        int primerHijoId = listaHijos.First().ID_Usuario;

                        double promedio = 0.0;
                        var notasCalif = _context.Calificaciones
                            .Where(c => c.ID_Estudiante == primerHijoId)
                            .ToList()
                            .GroupBy(c => new { MateriaNorm = (c.Materia ?? "").Trim().ToLower(), c.Periodo })
                            .Select(g => (double)g.OrderByDescending(x => x.ID_Calificacion).First().Nota)
                            .ToList();

                        if (notasCalif.Any())
                        {
                            promedio = Math.Round(notasCalif.Average(), 1);
                        }
                        else
                        {
                            promedio = _context.EVALUACIONES
                                .Where(e => e.id_estudiante == primerHijoId)
                                .Select(e => (double?)e.nota)
                                .Average() ?? 0.0;
                        }

                        var listaAsistencias = _context.ASISTENCIAS
                            .Where(a => a.id_estudiante == primerHijoId)
                            .OrderByDescending(a => a.fecha)
                            .ToList();

                        var fallas = listaAsistencias.Count(a => a.estado != null && (a.estado.ToLower().Contains("falla") || a.estado.ToLower().Contains("ausente") || a.estado.Trim().ToLower() == "f"));
                        var presentes = listaAsistencias.Count(a => a.estado != null && (a.estado.ToLower().Contains("presente") || a.estado.ToLower().Contains("asist") || a.estado.Trim().ToLower() == "p"));
                        var retardos = listaAsistencias.Count(a => a.estado != null && (a.estado.ToLower().Contains("retardo") || a.estado.Trim().ToLower() == "r"));

                        var listaCitaciones = _context.CITACIONES
                                                      .Where(c => c.id_estudiante == primerHijoId)
                                                      .OrderByDescending(c => c.fecha)
                                                      .ToList();

                        var listaObservaciones = _context.ObservacionesEstudiante
                            .Where(o => o.id_estudiante == primerHijoId)
                            .OrderByDescending(o => o.fecha)
                            .ToList();

                        ViewBag.TotalCitaciones = listaCitaciones.Count;
                        ViewBag.TotalObservaciones = listaObservaciones.Count;
                        ViewBag.PromedioRapido = promedio.ToString("0.0");
                        ViewBag.FallasRapidas = fallas;
                        ViewBag.PresentesRapidos = presentes;
                        ViewBag.RetardosRapidos = retardos;
                        ViewBag.ListaHijos = listaHijos;
                        ViewBag.ListaAsistencias = listaAsistencias;
                        ViewBag.ListaCitaciones = listaCitaciones;
                        ViewBag.ListaObservaciones = listaObservaciones;
                    }
                }
                else
                {
                    return RedirectToAction("Index", "Login");
                }
            }

            // 5. Lógica específica para el ADMIN y el COORDINADOR (Matrículas y Reportes Pro)
            if (rolActivo == "admin" || rolActivo == "coordinador")
            {
                var anioActual = DateTime.Now.Year;

                ViewBag.TotalMatriculadosActivos = _context.Matriculas.Count(m => m.estado != null && (m.estado.ToLower() == "activa" || m.estado.ToLower() == "activo"));
                ViewBag.MatriculasEsteAnio = _context.Matriculas.Count(m => m.ano == anioActual);
                ViewBag.MatriculasFinalizadas = _context.Matriculas.Count(m => m.estado != null && m.estado.ToLower() == "finalizada");

                var certsExternos = _context.CertificadosEstudioExterno
                    .Where(c => c.Activo)
                    .GroupBy(c => c.IdEstudiante)
                    .Select(g => new
                    {
                        IdEstudiante = g.Key,
                        Verificados = g.Count(x => x.EstadoVerificacion == "Verificado"),
                        Pendientes = g.Count(x => x.EstadoVerificacion == "Pendiente de verificación")
                    })
                    .ToDictionary(k => k.IdEstudiante, v => v);

                var cursosDict = _context.Cursos.ToDictionary(c => c.id_curso, c => c.nombre_curso);

                var rawMatriculas = (from m in _context.Matriculas
                                     join e in _context.ESTUDIANTE on m.id_estudiante equals e.id_estudiante
                                     orderby m.fecha_matricula descending
                                     select new
                                     {
                                         m.id_matricula,
                                         m.id_estudiante,
                                         NombreEstudiante = e.nombre + " " + e.apellido,
                                         e.codigo_estudiante,
                                         m.grado_solicitado,
                                         m.id_curso,
                                         m.fecha_matricula,
                                         m.periodo_academico,
                                         m.ano,
                                         m.estado,
                                         m.estado_academico,
                                         m.estado_documental,
                                         m.documentos_pendientes,
                                         m.observaciones
                                     })
                                     .ToList();

                var listaMatriculas = rawMatriculas.Select(m =>
                {
                    string nombreCurso = "Sin asignar";
                    if (m.id_curso.HasValue && cursosDict.TryGetValue(m.id_curso.Value, out var cNom))
                    {
                        nombreCurso = cNom;
                    }
                    int grado = m.grado_solicitado ?? MatriculaAcademicaService.ExtraerGrado(nombreCurso, 6);
                    certsExternos.TryGetValue(m.id_estudiante, out var certInfo);

                    // Determinar estado académico previo descriptivo
                    string estadoPrevio = "Verificar requisitos";
                    if (grado <= 6)
                    {
                        if (certInfo != null && certInfo.Verificados >= 5)
                            estadoPrevio = "Primaria acreditada (1°-5°)";
                        else if (certInfo != null && certInfo.Pendientes > 0)
                            estadoPrevio = $"{certInfo.Pendientes} cert. pendiente(s)";
                        else
                            estadoPrevio = "Requiere cert. 5°";
                    }
                    else
                    {
                        int gradoPrev = grado - 1;
                        estadoPrevio = $"Prerrequisito: Grado {gradoPrev}°";
                    }

                    return new MatriculaAdminItemViewModel
                    {
                        IdMatricula = m.id_matricula,
                        IdEstudiante = m.id_estudiante,
                        NombreEstudiante = m.NombreEstudiante,
                        CodigoEstudiante = m.codigo_estudiante,
                        GradoSolicitado = grado,
                        IdCurso = m.id_curso,
                        NombreCurso = nombreCurso,
                        Grado = grado,
                        FechaMatricula = m.fecha_matricula,
                        PeriodoAcademico = m.periodo_academico ?? "",
                        Anio = m.ano,
                        Estado = string.IsNullOrWhiteSpace(m.estado) ? "Registrada" : m.estado,
                        EstadoAcademico = string.IsNullOrWhiteSpace(m.estado_academico) ? "Pendiente de resultado" : m.estado_academico,
                        EstadoDocumental = string.IsNullOrWhiteSpace(m.estado_documental) ? "Pendiente de revisión" : m.estado_documental,
                        EstadoAcademicoAnterior = estadoPrevio,
                        DocumentosPendientes = m.documentos_pendientes,
                        Observaciones = m.observaciones,
                        CertificadosExternosVerificados = certInfo?.Verificados ?? 0,
                        CertificadosExternosPendientes = certInfo?.Pendientes ?? 0
                    };
                }).ToList();

                ViewBag.ListaMatriculas = listaMatriculas;
                ViewBag.TodosLosCursos = _context.Cursos.OrderBy(c => c.nombre_curso).ToList();

                // --- Cargar datos para Reportes Pro ---
                var repPro = new ReportesProViewModel();
                repPro.TotalEstudiantes = _context.ESTUDIANTE.Count();

                // 1. Rendimiento Académico Anual
                if (_context.Calificaciones.Any())
                {
                    repPro.TotalCalificaciones = _context.Calificaciones.Count();
                    repPro.PromedioInstitucional = Math.Round((double)_context.Calificaciones.Average(c => (double)c.Nota), 2);
                    repPro.Aprobados = _context.Calificaciones.Count(c => c.Nota >= 3.0m);
                    repPro.Reprobados = _context.Calificaciones.Count(c => c.Nota < 3.0m);

                    repPro.PromediosPorMateria = _context.Calificaciones
                        .GroupBy(c => c.Materia)
                        .Select(g => new MateriaPromedioItem
                        {
                            Materia = string.IsNullOrWhiteSpace(g.Key) ? "General" : g.Key,
                            Promedio = Math.Round((double)g.Average(c => (double)c.Nota), 2)
                        })
                        .ToList();
                }
                else if (_context.EVALUACIONES.Any())
                {
                    repPro.TotalCalificaciones = _context.EVALUACIONES.Count();
                    repPro.PromedioInstitucional = Math.Round((double)_context.EVALUACIONES.Average(e => (double)e.nota), 2);
                    repPro.Aprobados = _context.EVALUACIONES.Count(e => e.nota >= 3.0m);
                    repPro.Reprobados = _context.EVALUACIONES.Count(e => e.nota < 3.0m);

                    repPro.PromediosPorMateria = (from ev in _context.EVALUACIONES
                                                  join m in _context.MATERIA on ev.id_materia equals m.id_materia into mGroup
                                                  from mat in mGroup.DefaultIfEmpty()
                                                  group ev by mat != null ? mat.nombre_materia : $"Materia {ev.id_materia}" into g
                                                  select new MateriaPromedioItem
                                                  {
                                                      Materia = g.Key,
                                                      Promedio = Math.Round((double)g.Average(e => (double)e.nota), 2)
                                                  }).ToList();
                }

                if (repPro.TotalCalificaciones > 0)
                {
                    repPro.PorcentajeAprobacion = Math.Round((double)repPro.Aprobados / repPro.TotalCalificaciones * 100, 1);
                    repPro.PorcentajeReprobacion = Math.Round((double)repPro.Reprobados / repPro.TotalCalificaciones * 100, 1);
                }

                // 2. Convivencia y Permanencia
                repPro.TotalAsistencias = _context.ASISTENCIAS.Count();
                if (repPro.TotalAsistencias > 0)
                {
                    repPro.AsistenciasPresentes = _context.ASISTENCIAS.Count(a => a.estado != null && (a.estado.ToLower() == "presente" || a.estado.ToLower() == "asistio"));
                    repPro.PorcentajeAsistencia = Math.Round((double)repPro.AsistenciasPresentes / repPro.TotalAsistencias * 100, 1);
                }

                repPro.TotalMatriculas = _context.Matriculas.Count();
                if (repPro.TotalMatriculas > 0)
                {
                    repPro.Desertores = _context.Matriculas.Count(m => m.estado != null && (m.estado.ToLower() == "retirado" || m.estado.ToLower() == "cancelada" || m.estado.ToLower() == "inactiva"));
                    repPro.PorcentajeDesercion = Math.Round((double)repPro.Desertores / repPro.TotalMatriculas * 100, 1);
                }

                // 3. Matrícula por Grado y Género
                int[] listaGrados = new[] { 6, 7, 8, 9, 10, 11 };
                foreach (var gr in listaGrados)
                {
                    repPro.MatriculasPorGrado[gr] = _context.Matriculas.Count(m => m.id_curso == gr);
                }

                var generosEstudiantes = (from u in _context.Usuarios
                                          where u.ROL != null && u.ROL.ToLower() == "estudiante"
                                          select u.GENERO).ToList();

                repPro.TotalHombres = generosEstudiantes.Count(g => !string.IsNullOrEmpty(g) && (g.Trim().ToLower() == "masculino" || g.Trim().ToLower() == "m" || g.Trim().ToLower() == "hombre"));
                repPro.TotalMujeres = generosEstudiantes.Count(g => !string.IsNullOrEmpty(g) && (g.Trim().ToLower() == "femenino" || g.Trim().ToLower() == "f" || g.Trim().ToLower() == "mujer"));
                repPro.TotalSinGenero = generosEstudiantes.Count - (repPro.TotalHombres + repPro.TotalMujeres);

                ViewBag.ReportesPro = repPro;
            }

            // 6. Lógica específica para el ESTUDIANTE
            if (rolActivo == "estudiante")
            {
                if (int.TryParse(userIdStr, out int userId))
                {
                    var usuarioActual = _context.Usuarios.Find(userId);
                    var estudiante = _context.ESTUDIANTE
                        .FirstOrDefault(e => e.id_usuario == userId || (usuarioActual != null && e.email == usuarioActual.CORREO_ELECTRONICO));

                    int? gradoEstudiante = null;

                    if (estudiante != null)
                    {
                        // Tomamos la matrícula ACTIVA más reciente (por año y, si empatan, por id)
                        var matriculaActiva = _context.Matriculas
                            .Where(m => m.id_estudiante == estudiante.id_estudiante &&
                                m.estado != null &&
                                (m.estado.ToLower() == "activa" || m.estado.ToLower() == "activo"))
                            .OrderByDescending(m => m.ano)
                            .ThenByDescending(m => m.id_matricula)
                            .FirstOrDefault();

                        if (matriculaActiva != null)
                        {
                            if (matriculaActiva.id_curso.HasValue)
                            {
                                var cursoMat = _context.Cursos.Find(matriculaActiva.id_curso.Value);
                                if (cursoMat != null)
                                {
                                    gradoEstudiante = MatriculaAcademicaService.ExtraerGrado(cursoMat.nombre_curso, matriculaActiva.grado_solicitado ?? 6);
                                }
                                else
                                {
                                    gradoEstudiante = matriculaActiva.grado_solicitado;
                                }
                            }
                            else
                            {
                                gradoEstudiante = matriculaActiva.grado_solicitado;
                            }

                            if (!gradoEstudiante.HasValue && !string.IsNullOrEmpty(estudiante.curso_asignado))
                            {
                                gradoEstudiante = MatriculaAcademicaService.ExtraerGrado(estudiante.curso_asignado, 6);
                            }

                            var horarioEstudiante = _context.HORARIOS
                                .Where(h => h.id_curso == matriculaActiva.id_curso && h.publicado)
                                .OrderBy(h => h.dia)
                                .ThenBy(h => h.hora_inicio)
                                .ToList();

                            ViewBag.CursoId = matriculaActiva.id_curso;
                            ViewBag.Horario = horarioEstudiante;
                        }
                        else
                        {
                            if (!string.IsNullOrEmpty(estudiante.curso_asignado))
                            {
                                gradoEstudiante = MatriculaAcademicaService.ExtraerGrado(estudiante.curso_asignado, 6);
                            }
                            ViewBag.MensajeHorario = "No tienes una matrícula activa registrada.";
                        }
                    }

                    ViewBag.GradoEstudiante = gradoEstudiante;

                    // Cursos Extracurriculares para Estudiante
                    _context.AsegurarEsquemaExtracurriculares();
                    var inscripcionesEstudiante = _context.ExtraInscripciones
                        .Where(i => i.IdEstudiante == userId && (i.Estado == "Inscrito" || i.Estado == "PendienteAprobacion"))
                        .ToList();

                    var todosDocsSubidos = _context.ExtraDocumentosInscripciones.ToList();
                    var todosCursosExtra = _context.ExtraCursos
                        .Where(c => c.Activo)
                        .OrderBy(c => c.FechaInicio)
                        .ToList();

                    var listaViewModelExtra = todosCursosExtra.Select(c =>
                    {
                        var insc = inscripcionesEstudiante.FirstOrDefault(i => i.IdExtraCurso == c.IdExtraCurso);
                        var docsEst = insc != null ? todosDocsSubidos.Where(d => d.IdExtraInscripcion == insc.IdExtraInscripcion).ToList() : new List<ExtraDocumentoInscripcion>();
                        return new ExtraCursoItemViewModel
                        {
                            IdExtraCurso = c.IdExtraCurso,
                            Nombre = c.Nombre,
                            Descripcion = c.Descripcion,
                            Instructor = c.Instructor,
                            CuposTotales = c.CuposTotales,
                            CuposDisponibles = c.CuposDisponibles,
                            FechaInicio = c.FechaInicio,
                            FechaFin = c.FechaFin,
                            FechaInicioInscripcion = c.FechaInicioInscripcion,
                            FechaFinInscripcion = c.FechaFinInscripcion,
                            Activo = c.Activo,
                            GradoMin = c.GradoMin,
                            GradoMax = c.GradoMax,
                            Horario = c.Horario,
                            IdDocente = c.IdDocente,
                            TipoCurso = c.TipoCurso ?? "Deportivo",
                            DocumentosRequeridos = c.DocumentosRequeridos,
                            EstaInscrito = insc != null,
                            IdInscripcion = insc?.IdExtraInscripcion,
                            EstadoInscripcion = insc?.Estado ?? string.Empty,
                            FechaInscripcionEstudiante = insc?.FechaInscripcion,
                            DocumentosSubidos = docsEst
                        };
                    }).ToList();

                    ViewBag.CursosExtraEstudiante = listaViewModelExtra;
                    ViewBag.MisCursosExtraInscritos = listaViewModelExtra.Where(c => c.EstaInscrito).ToList();

                    // Cargar Materias del Estudiante para el módulo de Actividades
                    _context.AsegurarEsquemaActividades();
                    var materiasActividades = _context.Actividades
                        .Where(a => a.Activo)
                        .Select(a => a.Materia)
                        .Distinct()
                        .OrderBy(m => m)
                        .ToList();

                    var materiasBD = _context.MATERIA.Select(m => m.nombre_materia).Distinct().OrderBy(m => m).ToList();
                    if (!materiasBD.Any())
                    {
                        materiasBD = new List<string> {
                            "Matemáticas",
                            "Español y Literatura",
                            "Ciencias Naturales",
                            "Ciencias Sociales",
                            "Inglés",
                            "Tecnología e Informática",
                            "Educación Física",
                            "Ética y Valores"
                        };
                    }

                    var materiasEstudiante = materiasActividades.Union(materiasBD).Distinct().OrderBy(m => m).ToList();
                    ViewBag.MateriasEstudiante = materiasEstudiante;
                }
                else
                {
                    return RedirectToAction("Index", "Login");
                }
            }

            // Lógica para DOCENTE y ADMIN: Cursos Extracurriculares
            if (rolActivo == "docente" || rolActivo == "admin" || rolActivo == "profesor")
            {
                _context.AsegurarEsquemaExtracurriculares();
                var cursosExtraDocente = _context.ExtraCursos
                    .Where(c => c.Activo)
                    .OrderByDescending(c => c.IdExtraCurso)
                    .ToList();

                var cursosDocenteVM = cursosExtraDocente.Select(c => new ExtraCursoItemViewModel
                {
                    IdExtraCurso = c.IdExtraCurso,
                    Nombre = c.Nombre,
                    Descripcion = c.Descripcion,
                    Instructor = c.Instructor,
                    CuposTotales = c.CuposTotales,
                    CuposDisponibles = c.CuposDisponibles,
                    FechaInicio = c.FechaInicio,
                    FechaFin = c.FechaFin,
                    FechaInicioInscripcion = c.FechaInicioInscripcion,
                    FechaFinInscripcion = c.FechaFinInscripcion,
                    Activo = c.Activo,
                    GradoMin = c.GradoMin,
                    GradoMax = c.GradoMax,
                    Horario = c.Horario,
                    IdDocente = c.IdDocente,
                    TipoCurso = c.TipoCurso ?? "Deportivo",
                    DocumentosRequeridos = c.DocumentosRequeridos
                }).ToList();

                ViewBag.CursosExtraDocente = cursosDocenteVM;
            }

            // 7. Cargar notificaciones activas — el admin NO las ve en el dashboard
            if (rolActivo != "admin")
            {
                string rolNotif = rolActivo;
                if (rolNotif == "profesor") rolNotif = "docente";

                var notificaciones = _context.Notificaciones
                    .Include(n => n.Emisor)
                    .Where(n => n.Activa && (n.RolDestino == "todos" || n.RolDestino == rolNotif))
                    .OrderByDescending(n => n.FechaCreacion)
                    .Take(5)
                    .ToList();

                ViewBag.NotificacionesActivas = notificaciones;
            }

            // 8. Cargar lista de estudiantes y su curso asignado para Control de Asistencia y Observador
            _context.AsegurarEsquemaEstudiantes();
            _context.AsegurarEsquemaObservador();

            var estudiantesAsistencia = _context.Usuarios
                .Where(u => u.ROL != null && u.ROL.ToLower() == "estudiante" && u.ACTIVO)
                .OrderBy(u => u.APELLIDOS)
                .ThenBy(u => u.NOMBRES)
                .ToList();

            ViewBag.EstudiantesAsistencia = estudiantesAsistencia;

            var estudiantesEstLegacy = _context.ESTUDIANTE.ToList();
            var matriculasList = _context.Matriculas.ToList();
            var listaCursos = _context.Cursos.ToList();

            var estudianteGradosMap = new Dictionary<int, string>();
            foreach (var u in estudiantesAsistencia)
            {
                var est = estudiantesEstLegacy.FirstOrDefault(e => (e.id_usuario != null && e.id_usuario == u.ID_Usuario) || (e.email != null && u.CORREO_ELECTRONICO != null && e.email.ToLower() == u.CORREO_ELECTRONICO.ToLower()));
                if (est != null)
                {
                    if (!string.IsNullOrEmpty(est.curso_asignado))
                    {
                        estudianteGradosMap[u.ID_Usuario] = est.curso_asignado;
                    }
                    else
                    {
                        var mat = matriculasList.FirstOrDefault(m => m.id_estudiante == est.id_estudiante && (m.estado == null || m.estado.ToLower() == "activa" || m.estado.ToLower() == "activo" || m.estado == ""));
                        if (mat == null) mat = matriculasList.FirstOrDefault(m => m.id_estudiante == est.id_estudiante);
                        if (mat != null)
                        {
                            var cursoObj = listaCursos.FirstOrDefault(c => c.id_curso == mat.id_curso);
                            estudianteGradosMap[u.ID_Usuario] = cursoObj != null ? cursoObj.nombre_curso : mat.id_curso.ToString();
                        }
                    }
                }
            }
            ViewBag.EstudianteGradosMap = estudianteGradosMap;

            // 9. Cargar lista de cursos/grados para Control de Asistencia y Observador
            var cursosAsistencia = listaCursos
                .Select(c => c.nombre_curso)
                .Distinct()
                .OrderBy(n => {
                    var digits = new string(n.TakeWhile(char.IsDigit).ToArray());
                    return int.TryParse(digits, out int num) ? num : 999999;
                })
                .ThenBy(n => n)
                .ToList();

            ViewBag.CursosAsistencia = cursosAsistencia;

            var cursosDocenteLista = new List<string>();
            List<string> asignaturasDocenteLista = new();

            if (rolActivo == "docente")
            {
                if (int.TryParse(userIdStr, out int userIdDocente))
                {
                    var usr = _context.Usuarios.Find(userIdDocente);
                    string correoDoc = (usr?.CORREO_ELECTRONICO ?? "").Trim().ToLower();
                    string nombresDoc = (usr?.NOMBRES ?? "").Trim().ToLower();
                    string apellidosDoc = (usr?.APELLIDOS ?? "").Trim().ToLower();
                    string nombreCompletoDoc = $"{nombresDoc} {apellidosDoc}".Trim();

                    var profesoresDoc = _context.PROFESOR.ToList();
                    var idsProfesorDocente = profesoresDoc
                        .Where(p => (p.id_usuario != null && p.id_usuario == userIdDocente)
                                 || (!string.IsNullOrEmpty(p.email) && !string.IsNullOrEmpty(correoDoc) && p.email.Trim().ToLower() == correoDoc)
                                 || (!string.IsNullOrEmpty(p.nombre) && !string.IsNullOrEmpty(p.apellido) &&
                                     ($"{p.nombre.Trim()} {p.apellido.Trim()}".ToLower() == nombreCompletoDoc ||
                                      (nombresDoc.Contains(p.nombre.Trim().ToLower()) && apellidosDoc.Contains(p.apellido.Trim().ToLower())))))
                        .Select(p => p.id_profesor)
                        .ToList();

                    idsProfesorDocente.Add(userIdDocente);
                    idsProfesorDocente = idsProfesorDocente.Distinct().ToList();

                    // Cursos asignados en HORARIOS para este profesor
                    var cursoIdsHorario = _context.HORARIOS
                        .Where(h => idsProfesorDocente.Contains(h.id_profesor))
                        .Select(h => h.id_curso)
                        .Distinct()
                        .ToList();

                    if (cursoIdsHorario.Any())
                    {
                        cursosDocenteLista = listaCursos
                            .Where(c => cursoIdsHorario.Contains(c.id_curso))
                            .Select(c => c.nombre_curso)
                            .Distinct()
                            .OrderBy(n => {
                                var digits = new string(n.TakeWhile(char.IsDigit).ToArray());
                                return int.TryParse(digits, out int num) ? num : 999999;
                            })
                            .ThenBy(n => n)
                            .ToList();
                    }

                    // Materias asignadas en HORARIOS y PROFESOR_MATERIA
                    var materiaIdsHorario = _context.HORARIOS
                        .Where(h => idsProfesorDocente.Contains(h.id_profesor))
                        .Select(h => h.id_materia)
                        .Distinct()
                        .ToList();

                    var materiaIdsProfMateria = _context.PROFESOR_MATERIA
                        .Where(pm => idsProfesorDocente.Contains(pm.id_profesor))
                        .Select(pm => pm.id_materia)
                        .Distinct()
                        .ToList();

                    var todasMateriasIds = materiaIdsHorario.Union(materiaIdsProfMateria).Distinct().ToList();

                    if (todasMateriasIds.Any())
                    {
                        asignaturasDocenteLista = _context.MATERIA
                            .Where(m => todasMateriasIds.Contains(m.id_materia))
                            .Select(m => m.nombre_materia)
                            .Distinct()
                            .OrderBy(m => m)
                            .ToList();
                    }
                    else
                    {
                        var profAct = profesoresDoc.FirstOrDefault(p => idsProfesorDocente.Contains(p.id_profesor));
                        if (profAct != null && !string.IsNullOrWhiteSpace(profAct.especialidad))
                        {
                            asignaturasDocenteLista = profAct.especialidad
                                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                                .Select(s => s.Trim())
                                .Where(s => !string.IsNullOrEmpty(s))
                                .Distinct()
                                .ToList();
                        }
                    }
                }
            }
            else
            {
                cursosDocenteLista = cursosAsistencia ?? new List<string>();
                asignaturasDocenteLista = _context.MATERIA.Select(m => m.nombre_materia).Distinct().OrderBy(m => m).ToList();
            }

            ViewBag.AsignaturasDocente = asignaturasDocenteLista;
            ViewBag.CursosDocente = cursosDocenteLista;

            return View();
        }

        public IActionResult Perfil()
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            if (userId == null)
                return RedirectToAction("Index", "Login");

            var usuario = _context.Usuarios.Find(userId);
            if (usuario == null)
                return RedirectToAction("Index", "Login");

            string rolUser = (usuario.ROL ?? "").Trim().ToLower();
            if (rolUser == "profesor") rolUser = "docente";

            string userTarget = $"user_{userId}";

            var notificaciones = _context.Notificaciones
                .Include(n => n.Emisor)
                .Where(n => n.Activa && (n.RolDestino == "todos" || n.RolDestino == rolUser || n.RolDestino == userTarget))
                .OrderByDescending(n => n.FechaCreacion)
                .Take(10)
                .ToList();

            ViewBag.NotificacionesPerfil = notificaciones;

            return View(usuario);
        }

        // 1. Mostrar el formulario de edición
        public IActionResult EditarPerfil()
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            if (userId == null) return RedirectToAction("Index", "Login");

            var usuario = _context.Usuarios.Find(userId);
            if (usuario == null) return RedirectToAction("Index", "Login");

            return View(usuario);
        }

        // 2. Procesar la actualización
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ActualizarPerfil([Bind("TELEFONO,DIRECCION")] Usuario usuarioEditado)
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            if (userId == null) return RedirectToAction("Index", "Login");

            var usuarioBd = _context.Usuarios.Find(userId);
            if (usuarioBd == null) return RedirectToAction("Index", "Login");

            string? telefonoLimpio = string.IsNullOrWhiteSpace(usuarioEditado.TELEFONO)
                ? null
                : usuarioEditado.TELEFONO.Trim();
            string? direccionLimpia = string.IsNullOrWhiteSpace(usuarioEditado.DIRECCION)
                ? null
                : usuarioEditado.DIRECCION.Trim();

            if (telefonoLimpio != null && !System.Text.RegularExpressions.Regex.IsMatch(telefonoLimpio, @"^[0-9+\-\s()]{7,20}$"))
            {
                TempData["ErrorPerfil"] = "El número de teléfono debe tener entre 7 y 20 caracteres y contener solo dígitos, espacios o los símbolos +, -, ( ).";
                return RedirectToAction("EditarPerfil");
            }

            if (direccionLimpia != null && direccionLimpia.Length > 200)
            {
                TempData["ErrorPerfil"] = "La dirección de residencia no puede superar los 200 caracteres.";
                return RedirectToAction("EditarPerfil");
            }

            if (telefonoLimpio == usuarioBd.TELEFONO && direccionLimpia == usuarioBd.DIRECCION)
            {
                TempData["Mensaje"] = "No se detectaron cambios en tus datos de perfil.";
                return RedirectToAction("Perfil");
            }

            try
            {
                // El correo electrónico se actualiza únicamente por el flujo de confirmación (CorreoController).
                // Aquí solo se actualizan teléfono y dirección para evitar sobrescribir CORREO_ELECTRONICO con NULL.
                usuarioBd.TELEFONO = telefonoLimpio;
                usuarioBd.DIRECCION = direccionLimpia;

                // Crear notificación de actualización de perfil
                var notifPerfil = new Notificacion
                {
                    Titulo = "Perfil Actualizado",
                    Mensaje = "Has actualizado tus datos personales de perfil exitosamente.",
                    RolDestino = $"user_{userId}",
                    FechaCreacion = DateTime.Now,
                    ID_UsuarioEmisor = userId.Value,
                    Activa = true
                };
                _context.Notificaciones.Add(notifPerfil);

                _context.SaveChanges();
                TempData["Exito"] = "Perfil actualizado correctamente.";
                return RedirectToAction("Perfil");
            }
            catch (DbUpdateException ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Error ActualizarPerfil - DbUpdateException]: {ex.InnerException?.Message ?? ex.Message}");
                TempData["ErrorPerfil"] = "No fue posible guardar los cambios en la base de datos. Verifica los datos e inténtalo nuevamente.";
                return RedirectToAction("EditarPerfil");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Error ActualizarPerfil]: {ex.Message}");
                TempData["ErrorPerfil"] = "Ocurrió un error inesperado al actualizar tu perfil. Por favor, inténtalo de nuevo.";
                return RedirectToAction("EditarPerfil");
            }
        }

        // 3. Cambiar contraseña desde el perfil
        [HttpPost]
        public IActionResult CambiarContrasena(string contrasenaActual, string nuevaContrasena, string confirmar)
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            if (userId == null) return RedirectToAction("Index", "Login");

            var usuario = _context.Usuarios.Find(userId);
            if (usuario == null) return RedirectToAction("Index", "Login");

            if (!VerificarPassword(contrasenaActual, usuario.CONTRASEÑA))
            {
                ViewBag.ErrorPassword = "La contraseña actual es incorrecta.";
                return View("Perfil", usuario);
            }

            if (nuevaContrasena != confirmar)
            {
                ViewBag.ErrorPassword = "Las contraseñas nuevas no coinciden.";
                return View("Perfil", usuario);
            }

            if (nuevaContrasena == contrasenaActual)
            {
                ViewBag.ErrorPassword = "La nueva contraseña debe ser diferente a la actual.";
                return View("Perfil", usuario);
            }

            // Validación de contraseña segura (aporte de Andrés)
            if (!ValidarContrasenaSegura(nuevaContrasena, out string mensajeError))
            {
                ViewBag.ErrorPassword = mensajeError;
                return View("Perfil", usuario);
            }

            // Guardar en historial
            _context.HistorialPasswords.Add(new GU_HISTORIAL_PASSWORD
            {
                id_usuario = usuario.ID_Usuario,
                contrasena_hash = usuario.CONTRASEÑA,
                fecha_cambio = DateTime.Now
            });

            // Actualizar contraseña
            usuario.CONTRASEÑA = nuevaContrasena;

            // Crear notificación de cambio de contraseña
            var notifPassword = new Notificacion
            {
                Titulo = "Cambio de Contraseña",
                Mensaje = "Tu contraseña ha sido actualizada correctamente por motivos de seguridad.",
                RolDestino = $"user_{userId}",
                FechaCreacion = DateTime.Now,
                ID_UsuarioEmisor = userId.Value,
                Activa = true
            };
            _context.Notificaciones.Add(notifPassword);

            _context.SaveChanges();

            ViewBag.ExitoPassword = "Contraseña Se Actualizo Correctamente.";
            return View("Perfil", usuario);
        }

        // Endpoint AJAX para validar la contraseña actual sin recargar la página (aporte de Andrés)
        [HttpPost]
        public IActionResult ValidarContrasenaActual([FromBody] ValidarContrasenaRequest request)
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            if (userId == null) return Json(new { valido = false });

            var usuario = _context.Usuarios.Find(userId);
            if (usuario == null) return Json(new { valido = false });

            bool valido = VerificarPassword(request.ContrasenaActual, usuario.CONTRASEÑA);
            return Json(new { valido });
        }

        [HttpGet]
        public IActionResult RenovarSesion()
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            var rol = HttpContext.Session.GetString("UserRol");
            if (!userId.HasValue || string.IsNullOrEmpty(rol))
            {
                return Unauthorized();
            }
            return Ok();
        }

        // Endpoint AJAX para la campana de notificaciones del navbar
        [HttpGet]
        public IActionResult GetNotificacionesCampana()
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            if (userId == null) return Json(new { count = 0, items = Array.Empty<object>() });

            _context.AsegurarEsquemaNotificaciones();

            string rolSesion = (HttpContext.Session.GetString("UserRol") ?? "").Trim().ToLower();
            string rolNotif = rolSesion;
            if (rolNotif == "profesor") rolNotif = "docente";
            if (rolNotif == "admin") rolNotif = "admin_skip";

            string userTarget = $"user_{userId}";

            var leidasIds = _context.NotificacionesLeidas
                .Where(nl => nl.ID_Usuario == userId.Value)
                .Select(nl => nl.ID_Notificacion)
                .ToList();

            var now = DateTime.Now;

            var notifs = _context.Notificaciones
                .Where(n => n.Activa
                    && (n.RolDestino == "todos" || n.RolDestino == rolNotif || n.RolDestino == userTarget)
                    && (!leidasIds.Contains(n.ID_Notificacion))
                    && (n.FechaExpiracion == null || n.FechaExpiracion > now))
                .OrderByDescending(n => n.FechaCreacion)
                .Take(20)
                .Select(n => new
                {
                    n.ID_Notificacion,
                    n.Titulo,
                    n.Mensaje,
                    Fecha = n.FechaCreacion.ToString("dd/MM/yyyy HH:mm"),
                    n.RolDestino,
                    Prioridad = string.IsNullOrEmpty(n.Prioridad) ? "leve" : n.Prioridad.ToLower(),
                    FechaExpiracion = n.FechaExpiracion.HasValue ? n.FechaExpiracion.Value.ToString("dd/MM/yyyy HH:mm") : null
                })
                .ToList();

            return Json(new { count = notifs.Count, items = notifs });
        }

        // Endpoint AJAX para descartar / marcar como leída una notificación
        [HttpPost]
        public IActionResult MarcarNotificacionLeida([FromBody] MarcarLeidoRequest req)
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            if (userId == null || req == null || req.IdNotificacion <= 0)
                return Json(new { success = false, message = "Sesión inválida o datos incorrectos." });

            _context.AsegurarEsquemaNotificaciones();

            var notif = _context.Notificaciones.FirstOrDefault(n => n.ID_Notificacion == req.IdNotificacion);
            if (notif == null)
                return Json(new { success = false, message = "Notificación no encontrada." });

            if ((notif.Prioridad ?? "").Trim().ToLower() == "alta")
            {
                return Json(new { success = false, message = "Las notificaciones de prioridad alta no se pueden descartar." });
            }

            bool yaLeida = _context.NotificacionesLeidas.Any(nl => nl.ID_Notificacion == req.IdNotificacion && nl.ID_Usuario == userId.Value);
            if (!yaLeida)
            {
                _context.NotificacionesLeidas.Add(new NotificacionLeida
                {
                    ID_Notificacion = req.IdNotificacion,
                    ID_Usuario = userId.Value,
                    FechaLeido = DateTime.Now
                });
                _context.SaveChanges();
            }

            return Json(new { success = true });
        }

        // Otros métodos existentes
        public IActionResult Nosotros() => View();
        public IActionResult Contacto() => View();
        public IActionResult Cursos() => View();
        public IActionResult Blog() => View();
        public IActionResult Politicas() => View();
        public IActionResult Privacy() => View("Politicas");

        // ─── MÉTODOS PRIVADOS (Aportes de Andrés y Nicolás) ────────────────────────
        private bool VerificarPassword(string passwordIngresada, string passwordAlmacenada)
        {
            try
            {
                return BCrypt.Net.BCrypt.Verify(passwordIngresada, passwordAlmacenada);
            }
            catch
            {
                return passwordAlmacenada == passwordIngresada;
            }
        }

        private bool ValidarContrasenaSegura(string contrasena, out string mensaje)
        {
            if (contrasena.Length < 8)
            {
                mensaje = "La contraseña debe tener al menos 8 caracteres.";
                return false;
            }
            if (!contrasena.Any(char.IsUpper))
            {
                mensaje = "La contraseña debe contener al menos una letra mayúscula.";
                return false;
            }
            if (!contrasena.Any(char.IsLower))
            {
                mensaje = "La contraseña debe contener al menos una letra minúscula.";
                return false;
            }
            if (!contrasena.Any(char.IsDigit))
            {
                mensaje = "La contraseña debe contener al menos un número.";
                return false;
            }
            if (!contrasena.Any(c => "!@#$%^&*()_+-=[]{}|;':\",./<>?".Contains(c)))
            {
                mensaje = "La contraseña debe contener al menos un carácter especial (!@#$%^&*...).";
                return false;
            }
            mensaje = string.Empty;
            return true;
        }

        [HttpGet]
        public IActionResult ObtenerDetallesHijoAcudiente(int idEstudiante)
        {
            // Validación de seguridad de acceso para acudientes (aporte de Andrés)
            if (!AccesoEstudiantes.PuedeVerEstudiante(_context, HttpContext, idEstudiante))
            {
                bool sinSesion = string.IsNullOrEmpty(Permisos.RolActual(HttpContext));
                return new JsonResult(new
                {
                    success = false,
                    message = sinSesion ? "Sesión no válida." : "No tienes permiso para ver los datos de este estudiante."
                })
                { StatusCode = sinSesion ? 401 : 403 };
            }

            _context.AsegurarEsquemaObservador();

            // Resolver IDs asociados al estudiante (id_usuario y/o id_estudiante)
            var estObj = _context.ESTUDIANTE.FirstOrDefault(e => e.id_usuario == idEstudiante || e.id_estudiante == idEstudiante);
            var idsHijo = new List<int> { idEstudiante };
            if (estObj != null)
            {
                idsHijo.Add(estObj.id_estudiante);
                if (estObj.id_usuario.HasValue) idsHijo.Add(estObj.id_usuario.Value);
            }
            idsHijo = idsHijo.Distinct().ToList();

            // Notas / Promedio
            double promedio = 0.0;
            var notasCalif = _context.Calificaciones
                .Where(c => idsHijo.Contains(c.ID_Estudiante))
                .ToList()
                .GroupBy(c => new { MateriaNorm = (c.Materia ?? "").Trim().ToLower(), c.Periodo })
                .Select(g => (double)g.OrderByDescending(x => x.ID_Calificacion).First().Nota)
                .ToList();

            if (notasCalif.Any())
            {
                promedio = Math.Round(notasCalif.Average(), 1);
            }
            else
            {
                promedio = _context.EVALUACIONES
                    .Where(e => idsHijo.Contains(e.id_estudiante))
                    .Select(e => (double?)e.nota)
                    .Average() ?? 0.0;
            }

            // Asistencias
            var asistencias = _context.ASISTENCIAS
                .Where(a => idsHijo.Contains(a.id_estudiante))
                .OrderByDescending(a => a.fecha)
                .Select(a => new
                {
                    id = a.id_asistencia,
                    fecha = a.fecha.ToString("dd/MM/yyyy"),
                    estado = a.estado ?? "Presente",
                    justificacion = a.justificacion ?? ""
                })
                .ToList();

            var fallas = asistencias.Count(a => a.estado.ToLower().Contains("falla") || a.estado.ToLower().Contains("ausente") || a.estado.Trim().ToLower() == "f");
            var presentes = asistencias.Count(a => a.estado.ToLower().Contains("presente") || a.estado.ToLower().Contains("asist") || a.estado.Trim().ToLower() == "p");
            var retardos = asistencias.Count(a => a.estado.ToLower().Contains("retardo") || a.estado.Trim().ToLower() == "r");

            // Citaciones
            var citaciones = _context.CITACIONES
                .Where(c => idsHijo.Contains(c.id_estudiante))
                .OrderByDescending(c => c.fecha)
                .Select(c => new
                {
                    id = c.id_citacion,
                    asunto = c.asunto ?? "Citación a Padres",
                    mensaje = c.mensaje ?? "",
                    remitente = c.remitente ?? "Institución Educativa",
                    fecha = c.fecha.ToString("dd/MM/yyyy")
                })
                .ToList();

            // Observaciones
            var observaciones = _context.ObservacionesEstudiante
                .Where(o => idsHijo.Contains(o.id_estudiante))
                .OrderByDescending(o => o.fecha)
                .Select(o => new
                {
                    id = o.id_observacion,
                    tipo_nota = o.tipo_nota ?? "Seguimiento",
                    descripcion = o.descripcion ?? "",
                    docente = o.docente ?? "Docente",
                    fecha = o.fecha.ToString("dd/MM/yyyy")
                })
                .ToList();

            return Json(new
            {
                success = true,
                promedio = promedio.ToString("0.0"),
                fallas = fallas,
                presentes = presentes,
                retardos = retardos,
                totalCitaciones = citaciones.Count,
                totalObservaciones = observaciones.Count,
                asistencias = asistencias,
                citaciones = citaciones,
                observaciones = observaciones
            });
        }

       // ─── CAMBIO DE IDIOMA (INTERNACIONALIZACIÓN ES / EN) ────────────────────────
        [HttpGet]
        [HttpPost]
        public IActionResult CambiarIdioma(string cultura, string? returnUrl = null)
        {
            string idiomaValido = IdiomaService.NormalizarIdioma(cultura);

            // Eliminar la cookie antigua (.AspNetCore.Culture) que podía dejar el sitio en inglés
            Response.Cookies.Delete(
                Microsoft.AspNetCore.Localization.CookieRequestCultureProvider.DefaultCookieName,
                new CookieOptions { Path = "/" });
            Response.Cookies.Delete(IdiomaService.NombreCookieIdiomaAnterior, new CookieOptions { Path = "/" });

            Response.Cookies.Append(
                IdiomaService.NombreCookieIdioma,
                Microsoft.AspNetCore.Localization.CookieRequestCultureProvider.MakeCookieValue(
                    new Microsoft.AspNetCore.Localization.RequestCulture(idiomaValido)
                ),
                new CookieOptions
                {
                    // Sin "Expires": cookie de SESIÓN. Al cerrar el navegador se borra
                    // y la página vuelve a abrir en español (idioma por defecto).
                    IsEssential = true,
                    HttpOnly = false,
                    SameSite = SameSiteMode.Lax,
                    Path = "/"
                }
            );

            HttpContext.Session.SetString("IdiomaActual", idiomaValido);

            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return LocalRedirect(returnUrl);
            }

            return RedirectToAction("Index", "Home");
        }

        // ─── DESCARGA DIRECTA DEL APK MÓVIL (PROXY SIN EXPONER GITHUB) ────────────────────────
        [HttpGet]
        public async Task<IActionResult> DescargarAppMovil(
            [FromServices] IConfiguration config,
            [FromServices] IWebHostEnvironment env)
        {
            string apkUrl = config["AppMovil:ApkUrl"]
                ?? "https://github.com/PortalAultogesitonEducativa/Proyecto_PAE_1.3/releases/download/AppMovil/com.companyname.paeappmovil1.x0-Signed.apk";
            string nombreArchivo = config["AppMovil:NombreArchivo"] ?? "PAE-App-Movil.apk";

            try
            {
                var http = new System.Net.Http.HttpClient
                {
                    Timeout = TimeSpan.FromMinutes(3)
                };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ProyectoPAE/1.0");
                HttpContext.Response.RegisterForDispose(http);

                var response = await http.GetAsync(apkUrl, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                if (response.IsSuccessStatusCode)
                {
                    HttpContext.Response.RegisterForDispose(response);
                    var stream = await response.Content.ReadAsStreamAsync();
                    return File(stream, "application/vnd.android.package-archive", nombreArchivo);
                }
                response.Dispose();
            }
            catch
            {
                // Si GitHub no responde, intentamos servir el APK compilado localmente.
            }

            string rutaLocal = System.IO.Path.Combine(
                env.ContentRootPath,
                "PAE APP MOVIL 1.0", "bin", "Release", "net10.0-android", "publish",
                "com.companyname.paeappmovil1.x0-Signed.apk");

            if (System.IO.File.Exists(rutaLocal))
            {
                return PhysicalFile(rutaLocal, "application/vnd.android.package-archive", nombreArchivo);
            }

            return NotFound("El instalador de la aplicación móvil no está disponible en este momento.");
        }
    }

    // ─── CLASES AUXILIARES ──────────────────────────────
    public class ValidarContrasenaRequest
    {
        public string ContrasenaActual { get; set; }
    }

    public class MarcarLeidoRequest
    {
        public int IdNotificacion { get; set; }
    }
}