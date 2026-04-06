using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AForge.Video;
using AForge.Video.DirectShow;
using Tesseract;
using OCV = OpenCvSharp;

namespace Proyecto_senavicola.services
{
    public class ResultadoAnalisis
    {
        public double DiametroCm { get; set; }
        public double LargoCm { get; set; }
        public double VolumenCm3 { get; set; }
        public double VolumenBruto { get; set; }
        public double PxPorCm { get; set; }
        public int CuadrosDetect { get; set; }
        public string TextoOCR { get; set; }
        public bool HuevoDetectado { get; set; }
        public bool MedicionValida { get; set; }
        public string ModoEscala { get; set; }
        public string DiagEscala { get; set; }
        public double PesoEstable { get; set; }
        public bool PesoConfirmado { get; set; }
    }

    // ════════════════════════════════════════════════════════════════════════════
    //  CÁMARA SERVICE
    //  Maneja apertura, cierre y entrega de frames procesados
    // ════════════════════════════════════════════════════════════════════════════
    public class CamaraService : IDisposable
    {
        private FilterInfoCollection _videoDevices;
        private VideoCaptureDevice _videoSource;
        private readonly object _cameraLock = new object();
        private bool _disposed;

        public bool Activa { get; private set; }

        // Evento que dispara cada frame ya convertido a BitmapImage (listo para WPF)
        public event Action<BitmapImage> NuevoFrame;

        // El procesador de visión vive aquí
        private readonly EggVisionProcessor _processor;
        public EggVisionProcessor Processor => _processor;

        public CamaraService()
        {
            _processor = new EggVisionProcessor();
        }

        // ── Obtener lista de cámaras disponibles ─────────────────────────────
        public FilterInfoCollection ObtenerDispositivosVideo()
        {
            _videoDevices = new FilterInfoCollection(FilterCategory.VideoInputDevice);
            return _videoDevices;
        }

        // ── Iniciar cámara con el dispositivo seleccionado ───────────────────
        public bool Iniciar(FilterInfo dispositivo)
        {
            try
            {
                _videoSource = new VideoCaptureDevice(dispositivo.MonikerString);

                if (_videoSource.VideoCapabilities?.Length > 0)
                {
                    var mejorRes = _videoSource.VideoCapabilities
                        .OrderByDescending(c => c.AverageFrameRate)
                        .ThenByDescending(c =>
                        {
                            int w = c.FrameSize.Width;
                            return (w >= 640 && w <= 1280) ? w : w / 4;
                        })
                        .First();
                    _videoSource.VideoResolution = mejorRes;
                }

                _videoSource.NewFrame += OnNuevoFrame;
                _videoSource.Start();
                Activa = true;
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Cámara] Error al iniciar: {ex.Message}");
                DetenerSafe();
                return false;
            }
        }

        // ── Detener cámara de forma segura ───────────────────────────────────
        public void DetenerSafe()
        {
            lock (_cameraLock)
            {
                try
                {
                    if (_videoSource != null && _videoSource.IsRunning)
                    {
                        _videoSource.NewFrame -= OnNuevoFrame;
                        _videoSource.SignalToStop();
                        System.Threading.Tasks.Task.Run(() =>
                        {
                            try { _videoSource?.WaitForStop(); } catch { }
                        }).Wait(2000);
                    }
                    if (_videoSource != null)
                    {
                        try { _videoSource.NewFrame -= OnNuevoFrame; } catch { }
                        _videoSource = null;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Cámara] Error al detener: {ex.Message}");
                }
                finally
                {
                    Activa = false;
                }
            }
        }

        // ── Handler interno de cada frame ────────────────────────────────────
        private void OnNuevoFrame(object sender, NewFrameEventArgs e)
        {
            if (_disposed || !Activa) return;
            try
            {
                using var bmpOriginal = (System.Drawing.Bitmap)e.Frame.Clone();
                var bmpProcesado = _processor.ProcesarFrame(bmpOriginal);
                var bi = ConvertirBitmapABitmapImage(bmpProcesado);
                bmpProcesado.Dispose();
                NuevoFrame?.Invoke(bi);
            }
            catch { }
        }

        // ── Conversión Bitmap → BitmapImage (WPF) ────────────────────────────
        private static BitmapImage ConvertirBitmapABitmapImage(System.Drawing.Bitmap bitmap)
        {
            using var ms = new MemoryStream();
            bitmap.Save(ms, System.Drawing.Imaging.ImageFormat.Bmp);
            ms.Position = 0;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.StreamSource = ms;
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DetenerSafe();
            _processor?.Dispose();
        }
    }

    // ════════════════════════════════════════════════════════════════════════════
    //  EggVisionProcessor
    //  Procesamiento de imagen: detección del huevo + OCR de la gramera
    // ════════════════════════════════════════════════════════════════════════════
    public class EggVisionProcessor : IDisposable
    {
        // ── Constantes ───────────────────────────────────────────────────────
        private const double DIAMETRO_HOJA_CM = 20.0;
        private const double MM_POR_CM = 10.0;

        // ── ROI del display de la gramera ────────────────────────────────────
        //  Ajusta estos valores hasta que el rectángulo NARANJA en el video
        //  enmarca exactamente el display LCD de tu gramera.
        //  Revisa %TEMP%\sf400_roi_color.png para verificar.
        private const double ROI_X1 = 0.35;
        private const double ROI_Y1 = 0.70;
        private const double ROI_X2 = 0.65;
        private const double ROI_Y2 = 0.90;

        private const double VISION_Y_MAX = 0.68;

        // ── Rangos válidos para un huevo ─────────────────────────────────────
        private const double EGG_LARGO_MIN = 4.0;
        private const double EGG_LARGO_MAX = 7.2;
        private const double EGG_DIAM_MIN = 3.0;
        private const double EGG_DIAM_MAX = 5.8;
        private const double EGG_VOL_MIN = 25.0;
        private const double EGG_VOL_MAX = 110.0;
        private const double EGG_LARGO_PROM = 5.8;

        private const double AR_MIN = 0.52;
        private const double AR_MAX = 0.93;
        private const double CIRC_MIN = 0.45;
        private const double AREA_MIN = 0.006;
        private const double AREA_MAX = 0.50;

        // ── Buffer de estabilización ─────────────────────────────────────────
        private const int BUF_VOL = 10;
        private const int BUF_PESO = 4;   // lecturas guardadas
        private const int REP_MIN = 2;   // lecturas iguales para confirmar
        private const double TOL_PESO = 2.5; // tolerancia en gramos
        private const int OCR_MS = 500; // intervalo mínimo entre OCR (ms)

        // ── Estado interno ───────────────────────────────────────────────────
        private TesseractEngine _tesseract;
        private readonly object _tLock = new object();
        private readonly object _resultLock = new object();
        private DateTime _lastOcr = DateTime.MinValue;
        private string _ocrCache = "";
        private bool _disposed;
        private readonly Queue<double> _qVol = new Queue<double>();
        private readonly Queue<double> _qPeso = new Queue<double>();
        private double _pesoEstable;
        private bool _pesoOk;
        private int _ocrDebugCounter;

        private ResultadoAnalisis _ultimoResultado = new ResultadoAnalisis();
        public ResultadoAnalisis UltimoResultado
        {
            get { lock (_resultLock) { return _ultimoResultado; } }
            private set { lock (_resultLock) { _ultimoResultado = value; } }
        }

        public EggVisionProcessor() => InicializarTesseract();

        // ════════════════════════════════════════════════════════════════════
        //  PROCESAMIENTO DE FRAME
        // ════════════════════════════════════════════════════════════════════
        public System.Drawing.Bitmap ProcesarFrame(System.Drawing.Bitmap src)
        {
            var frame = (System.Drawing.Bitmap)src.Clone();

            using var mat = BitmapToMat(frame);
            using var matTop = CropTop(mat);

            var (contorno, elipse, rect, huevoOk) = DetectarHuevo(matTop);
            var (pxPorCm, modoEscala, diagEscala) =
                DetectarEscalaConValidacion(matTop, rect, huevoOk);

            double dCm = 0, lCm = 0, volBruto = 0, volEstable = 0;
            int mm = 0;
            bool medOk = false;

            if (huevoOk && pxPorCm > 0)
            {
                if (elipse.HasValue)
                {
                    double e1 = elipse.Value.Size.Width / 2.0;
                    double e2 = elipse.Value.Size.Height / 2.0;
                    double aCm = Math.Max(e1, e2) / pxPorCm;
                    double bCm = Math.Min(e1, e2) / pxPorCm;
                    lCm = aCm * 2;
                    dCm = bCm * 2;
                    volBruto = (4.0 / 3.0) * Math.PI * aCm * bCm * bCm;
                }
                else
                {
                    dCm = rect.Width / pxPorCm;
                    lCm = rect.Height / pxPorCm;
                    double a = lCm / 2.0, b = dCm / 2.0;
                    volBruto = (4.0 / 3.0) * Math.PI * a * b * b;
                }

                medOk = lCm >= EGG_LARGO_MIN && lCm <= EGG_LARGO_MAX &&
                        dCm >= EGG_DIAM_MIN && dCm <= EGG_DIAM_MAX;

                if (medOk)
                {
                    mm = (int)Math.Round(lCm * MM_POR_CM);
                    volEstable = PushVol(volBruto);
                }
                else
                {
                    volEstable = _qVol.Count > 0 ? Mediana(_qVol.ToList()) : 0;
                }
            }
            else { _qVol.Clear(); }

            if ((DateTime.Now - _lastOcr).TotalMilliseconds > OCR_MS)
            {
                string t = EjecutarOCR(mat);
                PushPeso(t);
                _ocrCache = t;
                _lastOcr = DateTime.Now;
            }

            DibujarFrame(frame, contorno, elipse, rect, huevoOk, medOk,
                         pxPorCm, dCm, lCm, volEstable, volBruto, mm,
                         _ocrCache, modoEscala, diagEscala);

            UltimoResultado = new ResultadoAnalisis
            {
                DiametroCm = Math.Round(dCm, 2),
                LargoCm = Math.Round(lCm, 2),
                VolumenCm3 = Math.Round(volEstable, 3),
                VolumenBruto = Math.Round(volBruto, 3),
                PxPorCm = Math.Round(pxPorCm, 2),
                CuadrosDetect = mm,
                TextoOCR = _ocrCache,
                HuevoDetectado = huevoOk,
                MedicionValida = huevoOk && medOk,
                ModoEscala = modoEscala,
                DiagEscala = diagEscala,
                PesoEstable = _pesoEstable,
                PesoConfirmado = _pesoOk
            };

            return frame;
        }

        // ════════════════════════════════════════════════════════════════════
        //  OCR — PIPELINE PARA DISPLAY LCD DE GRAMERA
        // ════════════════════════════════════════════════════════════════════
        private string EjecutarOCR(OCV.Mat matCompleto)
        {
            try
            {
                // 1. Recortar ROI del display
                int rx1 = Clamp((int)(matCompleto.Width * ROI_X1), 0, matCompleto.Width - 10);
                int ry1 = Clamp((int)(matCompleto.Height * ROI_Y1), 0, matCompleto.Height - 10);
                int rx2 = Clamp((int)(matCompleto.Width * ROI_X2), rx1 + 10, matCompleto.Width);
                int ry2 = Clamp((int)(matCompleto.Height * ROI_Y2), ry1 + 10, matCompleto.Height);

                using var roi = matCompleto[new OCV.Rect(rx1, ry1, rx2 - rx1, ry2 - ry1)].Clone();

                // 2. Escalar ×2
                using var roiX4 = new OCV.Mat();
                OCV.Cv2.Resize(roi, roiX4,
                    new OCV.Size(roi.Width * 2, roi.Height * 2),
                    interpolation: OCV.InterpolationFlags.Lanczos4);

                // 3. Convertir a grises
                using var gray = new OCV.Mat();
                OCV.Cv2.CvtColor(roiX4, gray, OCV.ColorConversionCodes.BGR2GRAY);

                // Debug cada 30 frames
                _ocrDebugCounter++;
                if (_ocrDebugCounter % 30 == 1)
                {
                    try
                    {
                        string tmp = Path.GetTempPath();
                        OCV.Cv2.ImWrite(Path.Combine(tmp, "sf400_roi_color.png"), roiX4);
                        OCV.Cv2.ImWrite(Path.Combine(tmp, "sf400_roi_gray.png"), gray);
                        System.Diagnostics.Debug.WriteLine($"[OCR debug] ROI guardado en {tmp}");
                    }
                    catch { }
                }

                // 4. Generar máscaras
                var mascaras = new List<(OCV.Mat m, string nombre)>();

                // Método A: CLAHE + Otsu — mejor para LCD con luz irregular
                {
                    using var clahe = OCV.Cv2.CreateCLAHE(6.0, new OCV.Size(4, 4));
                    var enh = new OCV.Mat();
                    clahe.Apply(gray, enh);
                    var mA = new OCV.Mat();
                    OCV.Cv2.Threshold(enh, mA, 0, 255,
                        OCV.ThresholdTypes.Binary | OCV.ThresholdTypes.Otsu);
                    enh.Dispose();
                    mascaras.Add((mA, "CLAHE+Otsu"));
                }

                // Método B: Otsu normal
                {
                    var mB = new OCV.Mat();
                    OCV.Cv2.Threshold(gray, mB, 0, 255,
                        OCV.ThresholdTypes.Binary | OCV.ThresholdTypes.Otsu);
                    mascaras.Add((mB, "Otsu-Normal"));
                }

                // Método C: Otsu invertido
                {
                    var mC = new OCV.Mat();
                    OCV.Cv2.Threshold(gray, mC, 0, 255,
                        OCV.ThresholdTypes.BinaryInv | OCV.ThresholdTypes.Otsu);
                    mascaras.Add((mC, "Otsu-Inv"));
                }

                // 5. Probar OCR con cada máscara
                string mejorResultado = "";
                foreach (var (mascara, nombre) in mascaras)
                {
                    using var kClose = OCV.Cv2.GetStructuringElement(
                        OCV.MorphShapes.Rect, new OCV.Size(3, 7));
                    using var paso1 = new OCV.Mat();
                    OCV.Cv2.MorphologyEx(mascara, paso1, OCV.MorphTypes.Close, kClose);

                    using var kOpen = OCV.Cv2.GetStructuringElement(
                        OCV.MorphShapes.Rect, new OCV.Size(2, 2));
                    using var paso2 = new OCV.Mat();
                    OCV.Cv2.MorphologyEx(paso1, paso2, OCV.MorphTypes.Open, kOpen);

                    double frac = (double)OCV.Cv2.CountNonZero(paso2)
                                  / (paso2.Width * paso2.Height);
                    if (frac < 0.01 || frac > 0.60)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[OCR {nombre}] frac={frac:P1} → descartada");
                        continue;
                    }

                    if (_ocrDebugCounter % 30 == 1)
                    {
                        try
                        {
                            OCV.Cv2.ImWrite(
                                Path.Combine(Path.GetTempPath(), $"sf400_mask_{nombre}.png"),
                                paso2);
                        }
                        catch { }
                    }

                    if (_tesseract == null) continue;

                    string res = IntentarTesseract(paso2, nombre, PageSegMode.SingleLine);
                    if (!EsNumeroValido(res))
                        res = IntentarTesseract(paso2, nombre, PageSegMode.SingleWord);

                    System.Diagnostics.Debug.WriteLine(
                        $"[OCR {nombre}] frac={frac:P1} → '{res}' " +
                        $"{(EsNumeroValido(res) ? "✅" : "❌")}");

                    if (EsNumeroValido(res))
                    {
                        mejorResultado = res;
                        break;
                    }
                }

                foreach (var (m, _) in mascaras) m.Dispose();
                return mejorResultado;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[OCR Error] {ex.Message}");
                return "";
            }
        }

        private string IntentarTesseract(OCV.Mat binMat, string debug, PageSegMode psm)
        {
            try
            {
                using var bmp = MatToBitmap(binMat);
                lock (_tLock)
                {
                    _tesseract.SetVariable("tessedit_char_whitelist", "0123456789.");
                    _tesseract.SetVariable("classify_bln_numeric_mode", "1");
                    using var pix = PixConverter.ToPix(bmp);
                    using var page = _tesseract.Process(pix, psm);
                    string txt = page.GetText().Trim();
                    return System.Text.RegularExpressions.Regex
                        .Replace(txt, @"[^0-9.]", "").Trim();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Tesseract {debug}] {ex.Message}");
                return "";
            }
        }

        private static bool EsNumeroValido(string txt)
        {
            if (string.IsNullOrWhiteSpace(txt)) return false;
            if (!double.TryParse(txt,
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out double v)) return false;

            bool esRangoDirecto = (v >= 15.0 && v <= 200.0);
            bool esRangoX10 = !txt.Contains('.') && v > 200.0 && v <= 2000.0;
            return esRangoDirecto || esRangoX10;
        }

        // ════════════════════════════════════════════════════════════════════
        //  BUFFER DE PESO
        // ════════════════════════════════════════════════════════════════════
        private void PushPeso(string ocr)
        {
            if (string.IsNullOrWhiteSpace(ocr)) { _pesoOk = false; return; }

            string s = System.Text.RegularExpressions.Regex
                .Replace(ocr.Trim(), @"[^0-9.]", "");
            if (string.IsNullOrEmpty(s)) { _pesoOk = false; return; }

            if (!double.TryParse(s,
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out double p)) { _pesoOk = false; return; }

            if (!s.Contains('.'))
            {
                if (p >= 10000 && p <= 99999) p /= 100.0;
                else if (p >= 200 && p <= 9999) p /= 10.0;
            }

            if (p < 5)
            {
                _pesoOk = false;
                _pesoEstable = 0;
                _qPeso.Clear();
                return;
            }

            if (p < 25 || p > 200)
            {
                _pesoOk = false;
                _qPeso.Clear();
                return;
            }

            _qPeso.Enqueue(p);
            if (_qPeso.Count > BUF_PESO) _qPeso.Dequeue();

            var lst = _qPeso.ToList();
            double cand = lst.Last();
            int iguales = lst.Count(x => Math.Abs(x - cand) <= TOL_PESO);

            if (iguales >= REP_MIN)
            {
                var sim = lst.Where(x => Math.Abs(x - cand) <= TOL_PESO).ToList();
                _pesoEstable = Math.Round(Mediana(sim), 1);
                _pesoOk = true;
                System.Diagnostics.Debug.WriteLine(
                    $"[Peso] ✅ ESTABILIZADO: {_pesoEstable:F1}g");
            }
            else { _pesoOk = false; }
        }

        // ════════════════════════════════════════════════════════════════════
        //  DETECCIÓN DE ESCALA
        // ════════════════════════════════════════════════════════════════════
        private (double px, string modo, string diag) DetectarEscalaConValidacion(
            OCV.Mat mat, OCV.Rect rectHuevo, bool huevoOk)
        {
            var candidatos = new List<(double px, string modo)>();
            double px1mm = MedirEscalaCuadricula(mat, 1.0);
            double px5mm = MedirEscalaCuadricula(mat, 5.0);
            if (px1mm > 5) candidatos.Add((px1mm, "Cuadrícula 1mm"));
            if (px5mm > 5) candidatos.Add((px5mm, "Cuadrícula 5mm"));

            var ampliados = new List<(double px, string modo)>();
            foreach (var (px, modo) in candidatos)
            {
                foreach (int f in new[] { 1, 2, 3, 4, 5 })
                {
                    double pxF = px * f;
                    if (pxF >= 15 && pxF <= 350)
                        ampliados.Add((pxF, f == 1 ? modo : $"{modo} ×{f}"));
                }
                foreach (int f in new[] { 2, 3, 4, 5 })
                {
                    double pxF = px / f;
                    if (pxF >= 15 && pxF <= 350)
                        ampliados.Add((pxF, $"{modo} ÷{f}"));
                }
            }

            if (huevoOk && rectHuevo.Width > 0 && rectHuevo.Height > 0)
            {
                double ejeMayorPx = Math.Max(rectHuevo.Width, rectHuevo.Height);
                foreach (var (pxC, modoC) in ampliados.OrderBy(x => x.px))
                {
                    double largo = ejeMayorPx / pxC;
                    if (largo >= EGG_LARGO_MIN && largo <= EGG_LARGO_MAX)
                        return (pxC, modoC, $"OK ejeMayor={ejeMayorPx:F0}px");
                }
                double pxInferido = ejeMayorPx / EGG_LARGO_PROM;
                if (pxInferido > 15 && pxInferido < 350)
                    return (pxInferido, "Inferida (huevo)", $"ejeMayor={ejeMayorPx:F0}px");
            }

            double pxHoja = MedirEscalaHoja(mat, DIAMETRO_HOJA_CM);
            if (pxHoja > 5) return (pxHoja, "Hoja circular", "OK");

            return (60.0, "Default (60px/cm)", $"px1mm={px1mm:F1} px5mm={px5mm:F1}");
        }

        private double MedirEscalaCuadricula(OCV.Mat mat, double mmPorLinea)
        {
            try
            {
                using var gray = new OCV.Mat();
                using var blur = new OCV.Mat();
                using var edges = new OCV.Mat();
                OCV.Cv2.CvtColor(mat, gray, OCV.ColorConversionCodes.BGR2GRAY);
                OCV.Cv2.GaussianBlur(gray, blur, new OCV.Size(3, 3), 0);
                OCV.Cv2.Canny(blur, edges, 15, 50);

                int thr = mmPorLinea < 2 ? 20 : 40;
                double minLen = mmPorLinea < 2 ? 12 : 25;
                double maxGap = mmPorLinea < 2 ? 5 : 12;

                var ls = OCV.Cv2.HoughLinesP(edges, 1, Math.PI / 180, thr, minLen, maxGap);
                if (ls == null || ls.Length < 6) return 0;

                var posH = new List<double>();
                var posV = new List<double>();
                foreach (var l in ls)
                {
                    double ang = Math.Abs(
                        Math.Atan2(l.P2.Y - l.P1.Y, l.P2.X - l.P1.X) * 180 / Math.PI);
                    if (ang < 10 || ang > 170) posH.Add((l.P1.Y + l.P2.Y) / 2.0);
                    else if (ang > 80 && ang < 100) posV.Add((l.P1.X + l.P2.X) / 2.0);
                }

                double espH = EspacioMediano(posH);
                double espV = EspacioMediano(posV);
                double esp = 0;
                if (espH > 2 && espV > 2) esp = (espH + espV) / 2.0;
                else if (espH > 2) esp = espH;
                else if (espV > 2) esp = espV;
                if (esp < 2) return 0;

                double pxPorCm = esp / (mmPorLinea / MM_POR_CM);
                return pxPorCm < 12 || pxPorCm > 280 ? 0 : pxPorCm;
            }
            catch { return 0; }
        }

        private double MedirEscalaHoja(OCV.Mat mat, double diametroCm)
        {
            try
            {
                using var gray = new OCV.Mat();
                using var blur = new OCV.Mat();
                OCV.Cv2.CvtColor(mat, gray, OCV.ColorConversionCodes.BGR2GRAY);
                OCV.Cv2.GaussianBlur(gray, blur, new OCV.Size(9, 9), 2);
                var cs = OCV.Cv2.HoughCircles(blur, OCV.HoughModes.Gradient,
                    1.2, mat.Width * 0.3, 80, 40, mat.Width / 6, mat.Width / 2);
                if (cs == null || cs.Length == 0) return 0;
                return (cs.Max(c => c.Radius) * 2) / diametroCm;
            }
            catch { return 0; }
        }

        private double EspacioMediano(List<double> pos)
        {
            if (pos.Count < 4) return 0;
            pos.Sort();
            var u = new List<double> { pos[0] };
            foreach (var p in pos) if (p - u[u.Count - 1] > 2) u.Add(p);
            if (u.Count < 4) return 0;
            var difs = new List<double>();
            for (int i = 1; i < u.Count; i++)
            {
                double d = u[i] - u[i - 1];
                if (d > 2 && d < 300) difs.Add(d);
            }
            if (difs.Count < 3) return 0;
            difs.Sort();
            double med = difs[difs.Count / 2];
            int ok = difs.Count(d => Math.Abs(d - med) / med < 0.35);
            return (double)ok / difs.Count < 0.55 ? 0 : med;
        }

        // ════════════════════════════════════════════════════════════════════
        //  DETECCIÓN DEL HUEVO
        // ════════════════════════════════════════════════════════════════════
        private (OCV.Point[] c, OCV.RotatedRect? el, OCV.Rect r, bool ok)
            DetectarHuevo(OCV.Mat mat)
        {
            try
            {
                using var hsv = new OCV.Mat();
                using var m1 = new OCV.Mat();
                using var m2 = new OCV.Mat();
                using var mask = new OCV.Mat();
                using var mor = new OCV.Mat();
                OCV.Cv2.CvtColor(mat, hsv, OCV.ColorConversionCodes.BGR2HSV);
                OCV.Cv2.InRange(hsv, new OCV.Scalar(5, 60, 80), new OCV.Scalar(30, 255, 255), m1);
                OCV.Cv2.InRange(hsv, new OCV.Scalar(15, 80, 100), new OCV.Scalar(35, 255, 255), m2);
                OCV.Cv2.BitwiseOr(m1, m2, mask);
                using var k = OCV.Cv2.GetStructuringElement(OCV.MorphShapes.Ellipse, new OCV.Size(9, 9));
                OCV.Cv2.MorphologyEx(mask, mor, OCV.MorphTypes.Close, k, iterations: 3);
                OCV.Cv2.MorphologyEx(mor, mor, OCV.MorphTypes.Open, k, iterations: 2);
                OCV.Cv2.FindContours(mor, out var cs, out _,
                    OCV.RetrievalModes.External, OCV.ContourApproximationModes.ApproxSimple);
                var r = MejorContorno(cs, mat.Rows * mat.Cols, mat);
                if (r.ok) return r;
            }
            catch { }

            try
            {
                using var gray = new OCV.Mat();
                using var blur = new OCV.Mat();
                using var th = new OCV.Mat();
                using var mor = new OCV.Mat();
                OCV.Cv2.CvtColor(mat, gray, OCV.ColorConversionCodes.BGR2GRAY);
                OCV.Cv2.GaussianBlur(gray, blur, new OCV.Size(9, 9), 2);
                OCV.Cv2.AdaptiveThreshold(blur, th, 255,
                    OCV.AdaptiveThresholdTypes.GaussianC,
                    OCV.ThresholdTypes.BinaryInv, 21, 4);
                using var k = OCV.Cv2.GetStructuringElement(OCV.MorphShapes.Ellipse, new OCV.Size(5, 5));
                OCV.Cv2.MorphologyEx(th, mor, OCV.MorphTypes.Close, k, iterations: 3);
                OCV.Cv2.FindContours(mor, out var cs, out _,
                    OCV.RetrievalModes.External, OCV.ContourApproximationModes.ApproxSimple);
                return MejorContorno(cs, mat.Rows * mat.Cols, mat);
            }
            catch { return (null, null, default, false); }
        }

        private (OCV.Point[] c, OCV.RotatedRect? el, OCV.Rect r, bool ok)
            MejorContorno(OCV.Point[][] cs, int imgArea, OCV.Mat matColor)
        {
            if (cs == null || cs.Length == 0) return (null, null, default, false);
            OCV.Point[] best = null;
            OCV.RotatedRect? elB = null;
            double score = 0;
            OCV.Rect rect = default;

            foreach (var c in cs)
            {
                double a = OCV.Cv2.ContourArea(c);
                if (a < imgArea * AREA_MIN || a > imgArea * AREA_MAX) continue;
                var br = OCV.Cv2.BoundingRect(c);
                double ar = (double)Math.Min(br.Width, br.Height) / Math.Max(br.Width, br.Height);
                if (ar < AR_MIN || ar > AR_MAX) continue;
                double per = OCV.Cv2.ArcLength(c, true);
                if (per < 1) continue;
                double cir = 4 * Math.PI * a / (per * per);
                if (cir < CIRC_MIN) continue;
                if (!EsColorDeHuevo(matColor, br)) continue;
                double sc = a * cir;
                if (sc <= score) continue;

                OCV.RotatedRect? elOpt = null;
                if (c.Length >= 5)
                {
                    try
                    {
                        var el = OCV.Cv2.FitEllipse(c);
                        if (el.Size.Width > 5 && el.Size.Height > 5)
                        {
                            double elAr = Math.Min(el.Size.Width, el.Size.Height)
                                        / Math.Max(el.Size.Width, el.Size.Height);
                            if (elAr >= AR_MIN && elAr <= AR_MAX) elOpt = el;
                        }
                    }
                    catch { }
                }
                score = sc; best = c; elB = elOpt; rect = br;
            }
            if (best == null) return (null, null, default, false);
            return (best, elB, rect, true);
        }

        private bool EsColorDeHuevo(OCV.Mat matColor, OCV.Rect br)
        {
            try
            {
                int margin = Math.Max(2, (int)(Math.Min(br.Width, br.Height) * 0.20));
                int x = Math.Max(0, br.X + margin);
                int y = Math.Max(0, br.Y + margin);
                int w = Math.Max(1, Math.Min(br.Width - margin * 2, matColor.Cols - x));
                int h = Math.Max(1, Math.Min(br.Height - margin * 2, matColor.Rows - y));
                using var crop = matColor[new OCV.Rect(x, y, w, h)].Clone();
                using var hsv = new OCV.Mat();
                OCV.Cv2.CvtColor(crop, hsv, OCV.ColorConversionCodes.BGR2HSV);
                var mean = OCV.Cv2.Mean(hsv);
                double hMean = mean.Val0, sMean = mean.Val1, vMean = mean.Val2;
                if (sMean < 35) return false;
                if (hMean >= 55 && hMean <= 95 && sMean > 50) return false;
                if (hMean >= 100 && hMean <= 140 && sMean > 50) return false;
                bool esNaranjaMarron =
                    (hMean >= 0 && hMean <= 35 && sMean > 40 && vMean > 60) ||
                    (hMean >= 165 && hMean <= 180 && sMean > 40 && vMean > 60);
                bool esBeige = hMean >= 10 && hMean <= 25 && sMean >= 25 && sMean < 70 && vMean >= 80;
                return esNaranjaMarron || esBeige;
            }
            catch { return true; }
        }

        // ════════════════════════════════════════════════════════════════════
        //  BUFFER DE VOLUMEN
        // ════════════════════════════════════════════════════════════════════
        private double PushVol(double v)
        {
            if (v < EGG_VOL_MIN || v > EGG_VOL_MAX)
                return _qVol.Count > 0 ? Mediana(_qVol.ToList()) : 0;
            _qVol.Enqueue(v);
            if (_qVol.Count > BUF_VOL) _qVol.Dequeue();
            return Mediana(_qVol.ToList());
        }

        // ════════════════════════════════════════════════════════════════════
        //  DIBUJAR FRAME
        // ════════════════════════════════════════════════════════════════════
        private void DibujarFrame(
            System.Drawing.Bitmap frame,
            OCV.Point[] cont, OCV.RotatedRect? elipse, OCV.Rect rect,
            bool huevoOk, bool medOk,
            double pxCm, double dCm, double lCm,
            double volEst, double volBruto, int mm,
            string ocr, string modo, string diag)
        {
            using var g = System.Drawing.Graphics.FromImage(frame);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            if (huevoOk)
            {
                var colorContorno = medOk
                    ? System.Drawing.Color.LimeGreen
                    : System.Drawing.Color.OrangeRed;

                if (cont != null && cont.Length > 2)
                {
                    var pts = Array.ConvertAll(cont, p => new System.Drawing.PointF(p.X, p.Y));
                    using var pc = new System.Drawing.Pen(colorContorno, 2.5f);
                    g.DrawPolygon(pc, pts);
                }
                if (elipse.HasValue)
                {
                    var el = elipse.Value;
                    using var pe = new System.Drawing.Pen(System.Drawing.Color.Magenta, 2f);
                    g.DrawEllipse(pe,
                        el.Center.X - el.Size.Width / 2f,
                        el.Center.Y - el.Size.Height / 2f,
                        el.Size.Width, el.Size.Height);
                }
                if (medOk)
                {
                    using var pm = new System.Drawing.Pen(System.Drawing.Color.Yellow, 1.8f);
                    pm.CustomStartCap = new System.Drawing.Drawing2D.AdjustableArrowCap(4, 4);
                    pm.CustomEndCap = new System.Drawing.Drawing2D.AdjustableArrowCap(4, 4);
                    int cy = rect.Y + rect.Height / 2;
                    int cx = rect.X + rect.Width / 2;
                    g.DrawLine(pm, rect.Left, cy, rect.Right, cy);
                    g.DrawLine(pm, cx, rect.Top, cx, rect.Bottom);
                    using var fm = new System.Drawing.Font("Segoe UI", 8f, System.Drawing.FontStyle.Bold);
                    g.DrawString($"∅ {dCm:F2} cm", fm, System.Drawing.Brushes.Yellow, rect.Right + 4, cy - 9);
                    g.DrawString($"↕ {lCm:F2} cm", fm, System.Drawing.Brushes.Yellow, cx + 4, rect.Bottom + 2);
                }
            }

            // Rectángulo naranja ROI display
            {
                int rx1 = (int)(frame.Width * ROI_X1);
                int ry1 = (int)(frame.Height * ROI_Y1);
                int rw = (int)(frame.Width * (ROI_X2 - ROI_X1));
                int rh = (int)(frame.Height * (ROI_Y2 - ROI_Y1));
                using var pr = new System.Drawing.Pen(System.Drawing.Color.Orange, 2f)
                { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
                g.DrawRectangle(pr, rx1, ry1, rw, rh);
                using var fr2 = new System.Drawing.Font("Segoe UI", 7.5f, System.Drawing.FontStyle.Bold);
                g.DrawString("ROI DISPLAY", fr2, System.Drawing.Brushes.Orange, rx1 + 2, ry1 - 16);
            }

            // Línea separadora
            {
                int ly = (int)(frame.Height * VISION_Y_MAX);
                using var pl = new System.Drawing.Pen(
                    System.Drawing.Color.FromArgb(100, System.Drawing.Color.DeepSkyBlue), 1.5f)
                { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
                g.DrawLine(pl, 0, ly, frame.Width, ly);
            }

            DibujarPanel(g, dCm, lCm, volEst, volBruto, mm, pxCm, modo, diag, huevoOk, medOk);

            if (!string.IsNullOrWhiteSpace(ocr))
            {
                using var fo = new System.Drawing.Font("Consolas", 9.5f);
                string lin = ocr.Replace("\n", " | ");
                if (lin.Length > 60) lin = lin.Substring(0, 60) + "…";
                var sz = g.MeasureString(lin, fo);
                int py = frame.Height - 32;
                g.FillRectangle(
                    new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(180, 0, 0, 0)),
                    5, py - 4, sz.Width + 8, sz.Height + 4);
                g.DrawString(lin, fo, System.Drawing.Brushes.Lime, 9, py);
            }
        }

        private void DibujarPanel(
            System.Drawing.Graphics g,
            double dCm, double lCm, double volEst, double volBruto,
            int mm, double pxCm, string modo, string diag,
            bool huevoOk, bool medOk)
        {
            int w = 275;
            int h = !huevoOk ? 58 : (medOk ? 220 : 140);
            var bg = System.Drawing.Color.FromArgb(180, 0, 0, 0);
            var bc = medOk ? System.Drawing.Color.LimeGreen
                   : huevoOk ? System.Drawing.Color.OrangeRed
                             : System.Drawing.Color.Gray;

            g.FillRectangle(new System.Drawing.SolidBrush(bg), 8, 8, w, h);
            g.DrawRectangle(new System.Drawing.Pen(
                System.Drawing.Color.FromArgb(200, bc), 1.2f), 8, 8, w, h);

            using var ft = new System.Drawing.Font("Segoe UI", 9f, System.Drawing.FontStyle.Bold);
            using var fv = new System.Drawing.Font("Segoe UI", 8.5f);
            using var fi = new System.Drawing.Font("Segoe UI", 8.5f, System.Drawing.FontStyle.Italic);

            int y = 14;
            g.DrawString("🥚 Medición de Huevo", ft, System.Drawing.Brushes.LimeGreen, 14, y); y += 20;

            if (!huevoOk)
            {
                g.DrawString("Sin huevo detectado", fi, System.Drawing.Brushes.Orange, 14, y);
                return;
            }
            if (!medOk)
            {
                g.DrawString("⚠ Escala en corrección…", ft, System.Drawing.Brushes.OrangeRed, 14, y); y += 18;
                Fila(g, fv, ref y, "Largo calc.:", $"{lCm:F2} cm", System.Drawing.Color.OrangeRed);
                Fila(g, fv, ref y, "Escala:", $"{pxCm:F1} px/cm — {modo}", System.Drawing.Color.Orange);
                return;
            }

            Fila(g, fv, ref y, "Diámetro (∅):", $"{dCm:F2} cm", System.Drawing.Color.Cyan);
            Fila(g, fv, ref y, "Largo:", $"{lCm:F2} cm", System.Drawing.Color.Cyan);
            Fila(g, fv, ref y, "Volumen estable:", $"{volEst:F3} cm³", System.Drawing.Color.Yellow);
            Fila(g, fv, ref y, "Volumen bruto:", $"{volBruto:F3} cm³",
                System.Drawing.Color.FromArgb(170, 210, 210, 0));
            Fila(g, fv, ref y, "Longitud:", $"{mm} mm", System.Drawing.Color.LightGray);
            Fila(g, fv, ref y, "Escala:", $"{pxCm:F1} px/cm", System.Drawing.Color.LightGray);
            Fila(g, fv, ref y, "Método:", modo, System.Drawing.Color.LightGreen);

            y += 4;
            if (_pesoOk)
            {
                using var fw = new System.Drawing.Font("Segoe UI", 11f, System.Drawing.FontStyle.Bold);
                g.DrawString($"Peso: {_pesoEstable:F1} g  ✓", fw, System.Drawing.Brushes.LimeGreen, 14, y);
            }
            else
            {
                g.DrawString("Peso: estabilizando…", fi,
                    new System.Drawing.SolidBrush(System.Drawing.Color.Orange), 14, y);
            }
        }

        private void Fila(System.Drawing.Graphics g, System.Drawing.Font f,
                          ref int y, string lbl, string val, System.Drawing.Color c)
        {
            g.DrawString(lbl, f, System.Drawing.Brushes.White, 14, y);
            g.DrawString(val, f, new System.Drawing.SolidBrush(c), 145, y);
            y += 18;
        }

        // ════════════════════════════════════════════════════════════════════
        //  UTILIDADES
        // ════════════════════════════════════════════════════════════════════
        private OCV.Mat CropTop(OCV.Mat mat)
        {
            int h = Math.Max(1, (int)(mat.Rows * VISION_Y_MAX));
            return mat[new OCV.Rect(0, 0, mat.Cols, Math.Min(h, mat.Rows))].Clone();
        }

        private static int Clamp(int v, int min, int max) =>
            v < min ? min : v > max ? max : v;

        private static double Mediana(List<double> l)
        {
            if (l == null || l.Count == 0) return 0;
            var s = l.OrderBy(x => x).ToList();
            int m = s.Count / 2;
            return s.Count % 2 == 0 ? (s[m - 1] + s[m]) / 2.0 : s[m];
        }

        // ════════════════════════════════════════════════════════════════════
        //  CONVERSIÓN BITMAP ↔ MAT
        // ════════════════════════════════════════════════════════════════════
        private static OCV.Mat BitmapToMat(System.Drawing.Bitmap bmp)
        {
            var r = new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(r,
                System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            try
            {
                int stride = Math.Abs(data.Stride);
                int lineWidth = bmp.Width * 3;
                var mat = new OCV.Mat(bmp.Height, bmp.Width, OCV.MatType.CV_8UC3);
                int matStep = (int)mat.Step();
                byte[] rowBuf = new byte[stride];
                for (int row = 0; row < bmp.Height; row++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(
                        IntPtr.Add(data.Scan0, row * stride), rowBuf, 0, stride);
                    System.Runtime.InteropServices.Marshal.Copy(
                        rowBuf, 0, IntPtr.Add(mat.Data, row * matStep), lineWidth);
                }
                return mat;
            }
            finally { bmp.UnlockBits(data); }
        }

        private static System.Drawing.Bitmap MatToBitmap(OCV.Mat matSrc)
        {
            OCV.Mat src = matSrc.IsContinuous() ? matSrc : matSrc.Clone();
            bool cloned = !ReferenceEquals(src, matSrc);
            OCV.Mat rgb;
            bool rgbCloned = false;
            if (src.Channels() == 1)
            {
                rgb = new OCV.Mat();
                OCV.Cv2.CvtColor(src, rgb, OCV.ColorConversionCodes.GRAY2BGR);
                rgbCloned = true;
            }
            else { rgb = src; }

            var bmp = new System.Drawing.Bitmap(rgb.Width, rgb.Height,
                System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            var data = bmp.LockBits(
                new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height),
                System.Drawing.Imaging.ImageLockMode.WriteOnly,
                System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            try
            {
                int lineWidth = rgb.Width * 3;
                int srcStep = (int)rgb.Step();
                int dstStride = Math.Abs(data.Stride);
                for (int row = 0; row < rgb.Height; row++)
                {
                    byte[] rowData = new byte[lineWidth];
                    System.Runtime.InteropServices.Marshal.Copy(
                        IntPtr.Add(rgb.Data, row * srcStep), rowData, 0, lineWidth);
                    System.Runtime.InteropServices.Marshal.Copy(
                        rowData, 0, IntPtr.Add(data.Scan0, row * dstStride), lineWidth);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
                if (rgbCloned) rgb.Dispose();
                if (cloned) src.Dispose();
            }
            return bmp;
        }

        // ════════════════════════════════════════════════════════════════════
        //  TESSERACT
        // ════════════════════════════════════════════════════════════════════
        private void InicializarTesseract()
        {
            _tesseract = null;
            string base_ = AppDomain.CurrentDomain.BaseDirectory;
            string[] rutas =
            {
                Path.Combine(base_, "tessdata"),
                Path.Combine(base_, "..", "..", "tessdata"),
                Path.Combine(base_, "..", "..", "..", "tessdata"),
                Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.CommonApplicationData),
                    "Tesseract-OCR", "tessdata"),
                @"C:\Program Files\Tesseract-OCR\tessdata",
                @"C:\Tesseract-OCR\tessdata",
            };
            string[][] langs =
            {
                new[] { "eng" },
                new[] { "spa", "eng" },
                new[] { "spa" }
            };
            foreach (var r in rutas)
            {
                string abs = Path.GetFullPath(r);
                if (!Directory.Exists(abs)) continue;
                foreach (var ls in langs)
                {
                    if (!ls.All(l => File.Exists(Path.Combine(abs, l + ".traineddata")))) continue;
                    try
                    {
                        string ls2 = string.Join("+", ls);
                        _tesseract = new TesseractEngine(abs, ls2, EngineMode.Default);
                        _tesseract.SetVariable("classify_bln_numeric_mode", "1");
                        _tesseract.SetVariable("tessedit_char_whitelist", "0123456789.");
                        System.Diagnostics.Debug.WriteLine($"[Tesseract] ✅ {abs} | {ls2}");
                        return;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[Tesseract] Fallo: {ex.Message}");
                        _tesseract = null;
                    }
                }
            }
            System.Diagnostics.Debug.WriteLine("[Tesseract] ⚠ No encontrado — OCR desactivado.");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_tLock) { _tesseract?.Dispose(); _tesseract = null; }
        }
    }
}