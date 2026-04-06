// ============================================================
//  view/pages/HuevosPage.xaml.cs
//  Solo lógica de negocio — sin cámara ni visión
//  La cámara vive en: services/EggVisionService.cs
// ============================================================

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data.SQLite;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AForge.Video.DirectShow;
using Proyecto_senavicola.data;
using Proyecto_senavicola.services;
using Proyecto_senavicola.view.dialogs;

namespace Proyecto_senavicola.view.pages
{
    public partial class HuevosPage : System.Windows.Controls.Page
    {
        // ── Colecciones de datos ─────────────────────────────────────────────
        private ObservableCollection<HuevoInventario> inventario;
        private ObservableCollection<HuevoVendido> vendidos;
        private ObservableCollection<HuevoDanado> danados;
        private ObservableCollection<HistorialMovimiento> historial;
        private ObservableCollection<LoteAves> lotesAves;
        private ObservableCollection<ProduccionGalpon> produccionPorGalpon;

        // ── Servicio de cámara (toda la lógica de visión va aquí) ────────────
        private readonly CamaraService _camaraService = new CamaraService();
        private System.Windows.Controls.Image _imagenCamara;

        // ── Estado del peso capturado ────────────────────────────────────────
        private double _pesoCapturaado = 0.0;
        private bool _pesoFueCapturado = false;
        private double _pesoActualGramera = 0.0;

        // ── Galpón seleccionado ──────────────────────────────────────────────
        private LoteAves _loteSeleccionado;

        // ════════════════════════════════════════════════════════════════════
        //  CONSTRUCTOR
        // ════════════════════════════════════════════════════════════════════
        public HuevosPage()
        {
            InitializeComponent();
            InicializarColecciones();

            // Conectar el evento de frame nuevo de la cámara a la UI
            _camaraService.NuevoFrame += OnNuevoFrameCamara;

            this.Loaded += Page_Loaded;
            this.Unloaded += Page_Unloaded;

            this.Loaded += (s, e) =>
            {
                var window = Window.GetWindow(this);
                if (window != null)
                    window.Closing += (ws, we) =>
                    {
                        _camaraService.DetenerSafe();
                        _camaraService.Dispose();
                    };
            };
        }

        // ════════════════════════════════════════════════════════════════════
        //  CICLO DE VIDA DE LA PÁGINA
        // ════════════════════════════════════════════════════════════════════
        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            navBar.SetModulo("🥚 Gestión de Huevos",
                             "Control y gestión de la producción de huevos");
            CargarGalponesDesdeDB();
            CargarInventarioDesdeDB();
            CargarVendidosDesdeDB();
            CargarDanadosDesdeDB();
            CargarHistorialDesdeDB();
            ActualizarEstadisticas();
            ActualizarTotales();
            ActualizarProduccionPorGalpon();
        }

        private void Page_Unloaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _camaraService.DetenerSafe();
                _camaraService.Dispose();
            }
            catch { }
        }

        // ════════════════════════════════════════════════════════════════════
        //  INICIALIZACIÓN DE COLECCIONES
        // ════════════════════════════════════════════════════════════════════
        private void InicializarColecciones()
        {
            inventario = new ObservableCollection<HuevoInventario>();
            vendidos = new ObservableCollection<HuevoVendido>();
            danados = new ObservableCollection<HuevoDanado>();
            historial = new ObservableCollection<HistorialMovimiento>();
            lotesAves = new ObservableCollection<LoteAves>();
            produccionPorGalpon = new ObservableCollection<ProduccionGalpon>();

            dgInventario.ItemsSource = inventario;
            dgVendidos.ItemsSource = vendidos;
            dgDanados.ItemsSource = danados;
            dgHistorial.ItemsSource = historial;
            dgProduccionGalpon.ItemsSource = produccionPorGalpon;
        }

        // ════════════════════════════════════════════════════════════════════
        //  CÁMARA — delega todo al CamaraService
        // ════════════════════════════════════════════════════════════════════
        private void ActivarCamara_Click(object sender, RoutedEventArgs e)
        {
            if (!_camaraService.Activa)
            {
                try
                {
                    var dispositivos = _camaraService.ObtenerDispositivosVideo();
                    if (dispositivos.Count == 0)
                    {
                        MessageBox.Show("No se detectaron cámaras.", "Sin Cámara",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    var dlg = new SeleccionCamaraDialog(dispositivos);
                    dlg.Owner = Window.GetWindow(this);
                    if (dlg.ShowDialog() == true && dlg.CamaraSeleccionada != null)
                    {
                        bool ok = _camaraService.Iniciar(dlg.CamaraSeleccionada);
                        if (!ok)
                        {
                            MessageBox.Show("No se pudo iniciar la cámara.", "Error",
                                MessageBoxButton.OK, MessageBoxImage.Error);
                            return;
                        }

                        // Crear el control de imagen en el border
                        _imagenCamara = new System.Windows.Controls.Image
                        {
                            Stretch = Stretch.Uniform,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        borderCamera.Child = _imagenCamara;

                        statusCamera.Fill = new SolidColorBrush(Color.FromRgb(76, 175, 80));
                        (sender as Button).Content = "📷 Desactivar Cámara";
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error al activar la cámara:\n{ex.Message}", "Error",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            else
            {
                _camaraService.DetenerSafe();

                statusCamera.Fill = new SolidColorBrush(Color.FromRgb(220, 53, 69));
                (sender as Button).Content = "📷 Activar Cámara";

                var sp = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                sp.Children.Add(new TextBlock
                {
                    Text = "📷",
                    FontSize = 80,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = Brushes.White,
                    Margin = new Thickness(0, 0, 0, 20)
                });
                sp.Children.Add(new TextBlock
                {
                    Text = "Cámara Desactivada",
                    FontSize = 18,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                borderCamera.Child = sp;
            }
        }

        // Recibe cada frame nuevo desde el servicio de cámara
        private void OnNuevoFrameCamara(BitmapImage frame)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (_imagenCamara != null && _camaraService.Activa)
                    {
                        _imagenCamara.Source = frame;
                        ActualizarPanelVision();
                    }
                }
                catch { }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        // Actualiza los labels del panel de visión con el último resultado
        private void ActualizarPanelVision()
        {
            var r = _camaraService.Processor?.UltimoResultado;
            if (r == null) return;

            try
            {
                if (statusCV != null)
                    statusCV.Fill = new SolidColorBrush(r.HuevoDetectado
                        ? Color.FromRgb(76, 175, 80)
                        : Color.FromRgb(220, 53, 69));

                if (txtEstadoCV != null)
                {
                    txtEstadoCV.Text = r.HuevoDetectado ? "⬤  Detectado" : "⬤  Sin huevo";
                    txtEstadoCV.Foreground = new SolidColorBrush(r.HuevoDetectado
                        ? Color.FromRgb(76, 175, 80)
                        : Color.FromRgb(255, 107, 107));
                }

                if (txtVisionDiametro != null)
                    txtVisionDiametro.Text = r.HuevoDetectado ? $"{r.DiametroCm:F2} cm" : "-- cm";
                if (txtVisionLargo != null)
                    txtVisionLargo.Text = r.HuevoDetectado ? $"{r.LargoCm:F2} cm" : "-- cm";
                if (txtVisionVolumen != null)
                    txtVisionVolumen.Text = r.HuevoDetectado ? $"{r.VolumenCm3:F3} cm³" : "-- cm³";
                if (txtVisionEscala != null)
                    txtVisionEscala.Text = $"{r.PxPorCm:F1} px/cm — {r.ModoEscala}";
                if (txtVisionCuadros != null)
                    txtVisionCuadros.Text = r.HuevoDetectado ? $"{r.CuadrosDetect} mm" : "-- mm";
                if (txtVisionOCR != null)
                    txtVisionOCR.Text = string.IsNullOrWhiteSpace(r.TextoOCR)
                        ? "Sin texto detectado"
                        : r.TextoOCR.Replace("\n", " ").Trim();
                if (txtResumenVolumen != null)
                    txtResumenVolumen.Text = r.HuevoDetectado ? $"{r.VolumenCm3:F3} cm³" : "--";
                if (txtResumenDiametro != null)
                    txtResumenDiametro.Text = r.HuevoDetectado ? $"{r.DiametroCm:F2} cm" : "--";

                // Mostrar peso solo si no hay uno ya capturado
                if (!_pesoFueCapturado)
                {
                    if (r.PesoConfirmado && r.PesoEstable > 0)
                    {
                        _pesoActualGramera = r.PesoEstable;
                        if (txtLecturaGramera != null)
                            txtLecturaGramera.Text = $"{r.PesoEstable:F1} g  ✅";

                        string tipo = ClasificarPorPeso(r.PesoEstable);
                        if (txtTipoAutomatico != null)
                        {
                            txtTipoAutomatico.Text = tipo;
                            txtTipoAutomatico.Foreground = ObtenerColorTipo(tipo);
                        }
                    }
                    else
                    {
                        if (txtLecturaGramera != null &&
                            !txtLecturaGramera.Text.EndsWith("✅"))
                            txtLecturaGramera.Text = "--- g";
                        if (txtTipoAutomatico != null)
                            txtTipoAutomatico.Text = "esperando...";
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[UI] ActualizarPanelVision: {ex.Message}");
            }
        }

        // ════════════════════════════════════════════════════════════════════
        //  CAPTURA Y REGISTRO DE PESO
        // ════════════════════════════════════════════════════════════════════
        private void CapturarPeso_Click(object sender, RoutedEventArgs e)
        {
            var r = _camaraService.Processor?.UltimoResultado;

            if (r != null && r.PesoConfirmado && r.PesoEstable > 0)
            {
                _pesoCapturaado = r.PesoEstable;
                _pesoFueCapturado = true;

                if (txtLecturaGramera != null)
                    txtLecturaGramera.Text = $"{_pesoCapturaado:F1} g  ✅";

                string tipo = ClasificarPorPeso(_pesoCapturaado);
                if (txtTipoAutomatico != null)
                {
                    txtTipoAutomatico.Text = tipo;
                    txtTipoAutomatico.Foreground = ObtenerColorTipo(tipo);
                }

                MessageBox.Show(
                    $"✅ Peso capturado: {_pesoCapturaado:F1} g\n" +
                    $"Clasificación: {tipo}\n\n" +
                    "Ahora presiona 'Registrar Huevo Detectado'.",
                    "Peso Capturado", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (_pesoActualGramera > 0)
            {
                var result = MessageBox.Show(
                    $"⚠ El peso aún se está estabilizando.\n\n" +
                    $"Última lectura: {_pesoActualGramera:F1} g\n\n" +
                    "¿Deseas usar esta lectura de todas formas?",
                    "Peso No Estabilizado", MessageBoxButton.YesNo, MessageBoxImage.Warning);

                if (result == MessageBoxResult.Yes)
                {
                    _pesoCapturaado = _pesoActualGramera;
                    _pesoFueCapturado = true;
                    if (txtLecturaGramera != null)
                        txtLecturaGramera.Text = $"{_pesoCapturaado:F1} g  ⚠";
                    string tipo = ClasificarPorPeso(_pesoCapturaado);
                    if (txtTipoAutomatico != null)
                    {
                        txtTipoAutomatico.Text = tipo;
                        txtTipoAutomatico.Foreground = ObtenerColorTipo(tipo);
                    }
                }
            }
            else
            {
                MessageBox.Show(
                    "❌ No se detectó peso en el display.\n\n" +
                    "Verifica que:\n" +
                    "• La cámara esté activa\n" +
                    "• El huevo esté sobre la gramera\n" +
                    "• El rectángulo NARANJA enmarca el display LCD\n" +
                    "• Haya buena iluminación\n\n" +
                    "💡 Revisa %TEMP%\\sf400_roi_color.png para diagnóstico",
                    "Sin Lectura", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void IniciarDeteccion_Click(object sender, RoutedEventArgs e)
        {
            if (!_camaraService.Activa)
            {
                MessageBox.Show("Debe activar la cámara primero.",
                    "Cámara Requerida", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (_loteSeleccionado == null)
            {
                MessageBox.Show("Por favor, selecciona un galpón primero.",
                    "Galpón Requerido", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!_pesoFueCapturado || _pesoCapturaado <= 0)
            {
                MessageBox.Show(
                    "⚠ Primero debes capturar el peso.\n\n" +
                    "1. Coloca el huevo en la gramera\n" +
                    "2. Espera que el display se estabilice\n" +
                    "3. Presiona '⚖ Capturar Peso'\n" +
                    "4. Luego presiona este botón",
                    "Peso No Capturado", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AgregarHuevoAutomatico(_pesoCapturaado);

            // Resetear para el siguiente huevo
            _pesoCapturaado = 0.0;
            _pesoFueCapturado = false;
            if (txtLecturaGramera != null) txtLecturaGramera.Text = "0.0 g";
            if (txtTipoAutomatico != null) txtTipoAutomatico.Text = "---";
        }

        // ════════════════════════════════════════════════════════════════════
        //  SELECCIÓN DE GALPÓN
        // ════════════════════════════════════════════════════════════════════
        private void CmbLoteAves_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var item = cmbLoteAves.SelectedItem as ComboBoxItem;
            if (item?.Tag is LoteAves galpon)
            {
                _loteSeleccionado = galpon;
                if (borderInfoLote != null && txtInfoLote != null)
                {
                    borderInfoLote.Visibility = Visibility.Visible;
                    txtInfoLote.Text =
                        $"Galpón: {galpon.Codigo} | Raza: {galpon.Raza} | Aves: {galpon.CantidadAves}";
                }
            }
            else
            {
                _loteSeleccionado = null;
                if (borderInfoLote != null)
                    borderInfoLote.Visibility = Visibility.Collapsed;
            }
        }

        // ════════════════════════════════════════════════════════════════════
        //  CLASIFICACIÓN MANUAL
        // ════════════════════════════════════════════════════════════════════
        private void AgregarHuevo_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_loteSeleccionado == null)
                {
                    MessageBox.Show("Por favor, selecciona un galpón antes de agregar huevos.",
                        "Galpón Requerido", MessageBoxButton.OK, MessageBoxImage.Warning);
                    cmbLoteAves.Focus();
                    return;
                }
                if (string.IsNullOrWhiteSpace(txtCantidad.Text) ||
                    string.IsNullOrWhiteSpace(txtPeso.Text))
                {
                    MessageBox.Show("Por favor, completa todos los campos.", "Campos Requeridos",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (!int.TryParse(txtCantidad.Text, out int cantidad) || cantidad <= 0)
                {
                    MessageBox.Show("La cantidad debe ser un entero mayor a cero.", "Valor Inválido",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (!double.TryParse(txtPeso.Text, out double peso) || peso <= 0)
                {
                    MessageBox.Show("El peso debe ser un número mayor a cero.", "Valor Inválido",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string tipo = ClasificarPorPeso(peso);
                string loteHuevos = $"H{DateTime.Now:yyyyMMddHHmmss}";

                var existente = inventario.FirstOrDefault(h =>
                    h.Tipo == tipo &&
                    h.LoteAvesId == _loteSeleccionado.Id &&
                    h.FechaIngreso.Date == DateTime.Today);

                if (existente != null)
                {
                    double pesoTotal = existente.PesoPromedio * existente.Cantidad;
                    int nuevaCant = existente.Cantidad + cantidad;
                    double nuevoPeso = (pesoTotal + (peso * cantidad)) / nuevaCant;
                    ActualizarHuevoDB(existente.Id, nuevaCant, nuevoPeso);
                    existente.Cantidad = nuevaCant;
                    existente.PesoPromedio = nuevoPeso;
                }
                else
                {
                    int nuevoId = InsertarHuevoDB(loteHuevos, _loteSeleccionado.Id,
                        tipo, cantidad, peso, "Manual");
                    inventario.Add(new HuevoInventario
                    {
                        Id = nuevoId,
                        Tipo = tipo,
                        Cantidad = cantidad,
                        PesoPromedio = peso,
                        FechaIngreso = DateTime.Now,
                        Lote = loteHuevos,
                        LoteAvesId = _loteSeleccionado.Id,
                        LoteAvesCodigo = _loteSeleccionado.Codigo
                    });
                }

                string det = $"Tipo:{tipo}|Cantidad:{cantidad}|Peso:{peso:F1}g|" +
                             $"Galpón:{_loteSeleccionado.Codigo}|Lote:{loteHuevos}";
                DatabaseHelper.RegistrarHistorial("Huevos", "Ingreso Manual", det,
                    AuthenticationService.UsuarioActual?.Id);
                RegistrarHistorialEnMemoria("Ingreso Manual", tipo, cantidad, det);

                txtCantidad.Text = "1";
                txtPeso.Text = "";
                txtTipoDetectado.Text = "";

                ActualizarEstadisticas();
                ActualizarTotales();
                ActualizarProduccionPorGalpon();

                MessageBox.Show(
                    $"✅ {cantidad} huevo(s) tipo {tipo} registrado(s).\n\n" +
                    $"Galpón: {_loteSeleccionado.Codigo}\nLote: {loteHuevos}",
                    "Éxito", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al agregar huevos: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void AgregarHuevoAutomatico(double peso)
        {
            string tipo = ClasificarPorPeso(peso);
            string loteHuevos = $"H{DateTime.Now:yyyyMMddHHmmss}";

            var existente = inventario.FirstOrDefault(h =>
                h.Tipo == tipo &&
                h.LoteAvesId == _loteSeleccionado.Id &&
                h.FechaIngreso.Date == DateTime.Today);

            if (existente != null)
            {
                double pesoTotal = existente.PesoPromedio * existente.Cantidad;
                int nuevaCant = existente.Cantidad + 1;
                double nuevoPeso = (pesoTotal + peso) / nuevaCant;
                ActualizarHuevoDB(existente.Id, nuevaCant, nuevoPeso);
                existente.Cantidad = nuevaCant;
                existente.PesoPromedio = nuevoPeso;
            }
            else
            {
                int nuevoId = InsertarHuevoDB(loteHuevos, _loteSeleccionado.Id,
                    tipo, 1, peso, "Automatico");
                inventario.Add(new HuevoInventario
                {
                    Id = nuevoId,
                    Tipo = tipo,
                    Cantidad = 1,
                    PesoPromedio = peso,
                    FechaIngreso = DateTime.Now,
                    Lote = loteHuevos,
                    LoteAvesId = _loteSeleccionado.Id,
                    LoteAvesCodigo = _loteSeleccionado.Codigo
                });
            }

            var rv = _camaraService.Processor?.UltimoResultado;
            string volInfo = (rv != null && rv.HuevoDetectado)
                ? $"|Diámetro:{rv.DiametroCm:F2}cm|Largo:{rv.LargoCm:F2}cm|" +
                  $"Volumen:{rv.VolumenCm3:F3}cm³|Escala:{rv.ModoEscala}"
                : "";
            string det = $"Tipo:{tipo}|Cantidad:1|Peso:{peso:F2}g|" +
                         $"Galpón:{_loteSeleccionado.Codigo}|Detección:IA{volInfo}";
            DatabaseHelper.RegistrarHistorial("Huevos", "Ingreso Automático", det,
                AuthenticationService.UsuarioActual?.Id);
            RegistrarHistorialEnMemoria("Ingreso Automático", tipo, 1, det);

            ActualizarEstadisticas();
            ActualizarTotales();
            ActualizarProduccionPorGalpon();

            string msgVol = (rv != null && rv.HuevoDetectado)
                ? $"\nVolumen: {rv.VolumenCm3:F3} cm³\n" +
                  $"Diámetro: {rv.DiametroCm:F2} cm | Largo: {rv.LargoCm:F2} cm"
                : "";
            MessageBox.Show(
                $"✅ Huevo tipo {tipo} registrado.\nPeso: {peso:F1}g\n" +
                $"Galpón: {_loteSeleccionado.Codigo}{msgVol}",
                "Registro Exitoso", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void TxtPeso_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (double.TryParse(txtPeso.Text, out double peso) && peso > 0)
                txtTipoDetectado.Text = ClasificarPorPeso(peso);
            else
                txtTipoDetectado.Text = "";
        }

        private string ClasificarPorPeso(double peso)
        {
            if (peso > 78) return "Jumbo";
            if (peso >= 67) return "AAA";
            if (peso >= 60) return "AA";
            if (peso >= 53) return "A";
            if (peso >= 46) return "B";
            return "C";
        }

        private SolidColorBrush ObtenerColorTipo(string tipo)
        {
            var c = tipo switch
            {
                "Jumbo" => Color.FromRgb(255, 193, 7),
                "AAA" => Color.FromRgb(76, 175, 80),
                "AA" => Color.FromRgb(76, 175, 80),
                "A" => Color.FromRgb(33, 150, 243),
                _ => Color.FromRgb(158, 158, 158),
            };
            return new SolidColorBrush(c);
        }

        // ════════════════════════════════════════════════════════════════════
        //  CRUD INVENTARIO
        // ════════════════════════════════════════════════════════════════════
        private void EditarHuevo_Click(object sender, RoutedEventArgs e)
        {
            var huevo = (sender as Button)?.Tag as HuevoInventario;
            if (huevo == null) return;

            var dialog = new EditarHuevoDialog(huevo);
            if (dialog.ShowDialog() == true)
            {
                var item = inventario.FirstOrDefault(h => h.Id == huevo.Id);
                if (item != null)
                {
                    ActualizarHuevoDB(item.Id, dialog.Cantidad, dialog.Peso);
                    item.Cantidad = dialog.Cantidad;
                    item.PesoPromedio = dialog.Peso;
                    dgInventario.Items.Refresh();

                    string det = $"Tipo:{item.Tipo}|Cantidad:{item.Cantidad}|" +
                                 $"Peso:{item.PesoPromedio:F2}g|Galpón:{item.LoteAvesCodigo}";
                    DatabaseHelper.RegistrarHistorial("Huevos", "Edición", det,
                        AuthenticationService.UsuarioActual?.Id);
                    RegistrarHistorialEnMemoria("Edición", item.Tipo, item.Cantidad, det);

                    ActualizarEstadisticas();
                    ActualizarTotales();
                    ActualizarProduccionPorGalpon();
                    MessageBox.Show("✅ Huevo actualizado correctamente.", "Éxito",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
        }

        private void EliminarHuevo_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var huevo = (sender as Button)?.Tag as HuevoInventario;
                if (huevo == null || !inventario.Contains(huevo))
                {
                    MessageBox.Show("No se pudo obtener la información del huevo.", "Error",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                var dialog = new MotivoEliminacionDialog(huevo);
                dialog.Owner = Window.GetWindow(this);

                if (dialog.ShowDialog() == true && dialog.Confirmado)
                {
                    int cantidadElim = dialog.Cantidad;
                    int nuevaCant = huevo.Cantidad - cantidadElim;

                    if (dialog.EsVendido)
                    {
                        double total = cantidadElim * (double)dialog.PrecioUnitario;
                        RegistrarVentaDB(huevo.Id, dialog.Cliente, cantidadElim,
                            (double)dialog.PrecioUnitario, total);
                        vendidos.Add(new HuevoVendido
                        {
                            Id = vendidos.Count > 0 ? vendidos.Max(v => v.Id) + 1 : 1,
                            Tipo = huevo.Tipo,
                            Cantidad = cantidadElim,
                            PrecioUnitario = (double)dialog.PrecioUnitario,
                            Total = total,
                            FechaVenta = DateTime.Now,
                            Cliente = dialog.Cliente,
                            LoteAvesCodigo = huevo.LoteAvesCodigo
                        });
                        string det = $"Tipo:{huevo.Tipo}|Cantidad:{cantidadElim}|" +
                                     $"Cliente:{dialog.Cliente}|Precio:{dialog.PrecioUnitario:F2}|" +
                                     $"Galpón:{huevo.LoteAvesCodigo}";
                        DatabaseHelper.RegistrarHistorial("Huevos", "Venta", det,
                            AuthenticationService.UsuarioActual?.Id);
                        RegistrarHistorialEnMemoria("Venta", huevo.Tipo, cantidadElim, det);
                    }
                    else
                    {
                        RegistrarDanadoDB(huevo.Id, cantidadElim,
                            dialog.MotivoDano, dialog.Observaciones);
                        danados.Add(new HuevoDanado
                        {
                            Id = danados.Count > 0 ? danados.Max(d => d.Id) + 1 : 1,
                            Tipo = huevo.Tipo,
                            Cantidad = cantidadElim,
                            Motivo = dialog.MotivoDano,
                            FechaRegistro = DateTime.Now,
                            Observaciones = dialog.Observaciones ?? "",
                            LoteAvesCodigo = huevo.LoteAvesCodigo
                        });
                        string det = $"Tipo:{huevo.Tipo}|Cantidad:{cantidadElim}|" +
                                     $"Motivo:{dialog.MotivoDano}|Galpón:{huevo.LoteAvesCodigo}";
                        DatabaseHelper.RegistrarHistorial("Huevos", "Daño", det,
                            AuthenticationService.UsuarioActual?.Id);
                        RegistrarHistorialEnMemoria("Daño", huevo.Tipo, cantidadElim, det);
                    }

                    if (nuevaCant <= 0)
                    {
                        string estado = dialog.EsVendido ? "Vendido" : "Dañado";
                        ReducirOEliminarHuevoDB(huevo.Id, 0, estado);
                        inventario.Remove(huevo);
                    }
                    else
                    {
                        ReducirOEliminarHuevoDB(huevo.Id, nuevaCant, "Disponible");
                        huevo.Cantidad = nuevaCant;
                        dgInventario.Items.Refresh();
                    }

                    ActualizarEstadisticas();
                    ActualizarTotales();
                    ActualizarProduccionPorGalpon();
                    dgInventario.Items.Refresh();
                    dgVendidos.Items.Refresh();
                    dgDanados.Items.Refresh();
                    dgHistorial.Items.Refresh();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"❌ Error:\n{ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ════════════════════════════════════════════════════════════════════
        //  CARGA DESDE BASE DE DATOS
        // ════════════════════════════════════════════════════════════════════
        private void CargarGalponesDesdeDB()
        {
            lotesAves.Clear();
            try
            {
                using var conn = DatabaseHelper.GetConnection();
                conn.Open();
                using (var p = new SQLiteCommand("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;", conn))
                    p.ExecuteNonQuery();

                const string sql = @"SELECT Id, Codigo, Nombre, Raza, CantidadAves
                                     FROM Galpones WHERE Activo = 1 ORDER BY Codigo";
                using var cmd = new SQLiteCommand(sql, conn);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    lotesAves.Add(new LoteAves
                    {
                        Id = reader.GetInt32(0),
                        Codigo = reader.GetString(1),
                        Raza = reader.GetString(3),
                        CantidadAves = reader.GetInt32(4),
                        FechaIngreso = DateTime.Now,
                        Estado = "Activo"
                    });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al cargar galpones: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }

            cmbLoteAves.Items.Clear();
            cmbLoteAves.Items.Add(new ComboBoxItem
            { Content = "Seleccionar galpón...", IsSelected = true, IsEnabled = false });
            foreach (var g in lotesAves)
                cmbLoteAves.Items.Add(new ComboBoxItem
                { Content = $"{g.Codigo} - {g.Raza} ({g.CantidadAves} aves)", Tag = g });

            if (lotesAves.Count == 0)
                MessageBox.Show(
                    "No hay galpones registrados.\nVe al módulo de Gestión de Gallinas.",
                    "Sin Galpones", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void CargarInventarioDesdeDB()
        {
            inventario.Clear();
            try
            {
                using var conn = DatabaseHelper.GetConnection();
                conn.Open();
                using (var p = new SQLiteCommand("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;", conn))
                    p.ExecuteNonQuery();

                const string sql = @"
                    SELECT h.Id, h.LoteHuevos, h.GalponId, h.Tipo, h.Cantidad,
                           h.PesoPromedio, h.FechaRecoleccion, g.Codigo
                    FROM Huevos h
                    LEFT JOIN Galpones g ON h.GalponId = g.Id
                    WHERE h.Estado = 'Disponible'
                    ORDER BY h.FechaRecoleccion DESC";
                using var cmd = new SQLiteCommand(sql, conn);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    inventario.Add(new HuevoInventario
                    {
                        Id = reader.GetInt32(0),
                        Lote = reader.GetString(1),
                        LoteAvesId = reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                        Tipo = reader.GetString(3),
                        Cantidad = reader.GetInt32(4),
                        PesoPromedio = reader.GetDouble(5),
                        FechaIngreso = reader.GetDateTime(6),
                        LoteAvesCodigo = reader.IsDBNull(7) ? "" : reader.GetString(7)
                    });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al cargar inventario: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CargarVendidosDesdeDB()
        {
            vendidos.Clear();
            try
            {
                using var conn = DatabaseHelper.GetConnection();
                conn.Open();
                using (var p = new SQLiteCommand("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;", conn))
                    p.ExecuteNonQuery();

                const string sql = @"
                    SELECT v.Id, h.Tipo, v.Cantidad, v.PrecioUnitario, v.Total,
                           v.FechaVenta, v.Cliente, g.Codigo
                    FROM VentasHuevos v
                    INNER JOIN Huevos h ON v.HuevoId = h.Id
                    LEFT JOIN Galpones g ON h.GalponId = g.Id
                    ORDER BY v.FechaVenta DESC";
                using var cmd = new SQLiteCommand(sql, conn);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    vendidos.Add(new HuevoVendido
                    {
                        Id = reader.GetInt32(0),
                        Tipo = reader.GetString(1),
                        Cantidad = reader.GetInt32(2),
                        PrecioUnitario = reader.GetDouble(3),
                        Total = reader.GetDouble(4),
                        FechaVenta = reader.GetDateTime(5),
                        Cliente = reader.GetString(6),
                        LoteAvesCodigo = reader.IsDBNull(7) ? "" : reader.GetString(7)
                    });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al cargar ventas: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CargarDanadosDesdeDB()
        {
            danados.Clear();
            try
            {
                using var conn = DatabaseHelper.GetConnection();
                conn.Open();
                using (var p = new SQLiteCommand("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;", conn))
                    p.ExecuteNonQuery();

                const string sql = @"
                    SELECT d.Id, h.Tipo, d.Cantidad, d.Motivo,
                           d.FechaRegistro, d.Observaciones, g.Codigo
                    FROM HuevosDanados d
                    INNER JOIN Huevos h ON d.HuevoId = h.Id
                    LEFT JOIN Galpones g ON h.GalponId = g.Id
                    ORDER BY d.FechaRegistro DESC";
                using var cmd = new SQLiteCommand(sql, conn);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    danados.Add(new HuevoDanado
                    {
                        Id = reader.GetInt32(0),
                        Tipo = reader.GetString(1),
                        Cantidad = reader.GetInt32(2),
                        Motivo = reader.GetString(3),
                        FechaRegistro = reader.GetDateTime(4),
                        Observaciones = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        LoteAvesCodigo = reader.IsDBNull(6) ? "" : reader.GetString(6)
                    });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al cargar dañados: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CargarHistorialDesdeDB()
        {
            historial.Clear();
            try
            {
                using var conn = DatabaseHelper.GetConnection();
                conn.Open();
                using (var p = new SQLiteCommand("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;", conn))
                    p.ExecuteNonQuery();

                const string sql = @"
                    SELECT h.Id, h.FechaHora, h.Accion, h.Detalle,
                           u.Nombre || ' ' || u.Apellido
                    FROM Historial h
                    LEFT JOIN Usuarios u ON h.UsuarioId = u.Id
                    WHERE h.Modulo = 'Huevos'
                    ORDER BY h.FechaHora DESC LIMIT 500";
                using var cmd = new SQLiteCommand(sql, conn);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    string detalle = reader.IsDBNull(3) ? "" : reader.GetString(3);
                    historial.Add(new HistorialMovimiento
                    {
                        Id = reader.GetInt32(0),
                        Fecha = reader.GetDateTime(1),
                        Accion = reader.GetString(2),
                        Tipo = ExtraerDelDetalle(detalle, "Tipo"),
                        Cantidad = int.TryParse(ExtraerDelDetalle(detalle, "Cantidad"),
                                       out int q) ? q : 0,
                        Usuario = reader.IsDBNull(4) ? "Sistema" : reader.GetString(4),
                        Detalles = detalle
                    });
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error cargando historial: {ex.Message}");
            }
        }

        private string ExtraerDelDetalle(string detalle, string clave)
        {
            if (string.IsNullOrEmpty(detalle)) return "";
            foreach (var parte in detalle.Split('|'))
            {
                var kv = parte.Split(':');
                if (kv.Length >= 2 && kv[0].Trim() == clave) return kv[1].Trim();
            }
            return "";
        }

        // ════════════════════════════════════════════════════════════════════
        //  PERSISTENCIA EN DB
        // ════════════════════════════════════════════════════════════════════
        private int InsertarHuevoDB(string loteHuevos, int galponId, string tipo,
                                    int cantidad, double pesoPromedio, string metodo = "Manual")
        {
            using var conn = DatabaseHelper.GetConnection();
            conn.Open();
            using (var p = new SQLiteCommand("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;", conn))
                p.ExecuteNonQuery();

            const string sql = @"
                INSERT INTO Huevos
                    (LoteHuevos,GalponId,Tipo,Cantidad,PesoPromedio,
                     FechaRecoleccion,MetodoClasificacion,Estado,UsuarioId)
                VALUES
                    (@lote,@galpon,@tipo,@cantidad,@peso,@fecha,@metodo,'Disponible',@usuario);
                SELECT last_insert_rowid();";
            using var cmd = new SQLiteCommand(sql, conn);
            cmd.Parameters.AddWithValue("@lote", loteHuevos);
            cmd.Parameters.AddWithValue("@galpon", galponId > 0 ? (object)galponId : DBNull.Value);
            cmd.Parameters.AddWithValue("@tipo", tipo);
            cmd.Parameters.AddWithValue("@cantidad", cantidad);
            cmd.Parameters.AddWithValue("@peso", pesoPromedio);
            cmd.Parameters.AddWithValue("@fecha", DateTime.Now);
            cmd.Parameters.AddWithValue("@metodo", metodo);
            cmd.Parameters.AddWithValue("@usuario",
                AuthenticationService.UsuarioActual?.Id > 0
                    ? (object)AuthenticationService.UsuarioActual.Id : DBNull.Value);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        private void ActualizarHuevoDB(int id, int cantidad, double pesoPromedio)
        {
            using var conn = DatabaseHelper.GetConnection();
            conn.Open();
            using (var p = new SQLiteCommand("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;", conn))
                p.ExecuteNonQuery();

            const string sql = "UPDATE Huevos SET Cantidad=@cantidad, PesoPromedio=@peso WHERE Id=@id";
            using var cmd = new SQLiteCommand(sql, conn);
            cmd.Parameters.AddWithValue("@cantidad", cantidad);
            cmd.Parameters.AddWithValue("@peso", pesoPromedio);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
        }

        private void ReducirOEliminarHuevoDB(int id, int nuevaCantidad, string nuevoEstado)
        {
            using var conn = DatabaseHelper.GetConnection();
            conn.Open();
            using (var p = new SQLiteCommand("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;", conn))
                p.ExecuteNonQuery();

            const string sql = "UPDATE Huevos SET Cantidad=@cantidad, Estado=@estado WHERE Id=@id";
            using var cmd = new SQLiteCommand(sql, conn);
            cmd.Parameters.AddWithValue("@cantidad", nuevaCantidad);
            cmd.Parameters.AddWithValue("@estado", nuevoEstado);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
        }

        private void RegistrarVentaDB(int huevoId, string cliente, int cantidad,
                                      double precioUnitario, double total)
        {
            using var conn = DatabaseHelper.GetConnection();
            conn.Open();
            using (var p = new SQLiteCommand("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;", conn))
                p.ExecuteNonQuery();

            const string sql = @"
                INSERT INTO VentasHuevos
                    (HuevoId,Cliente,Cantidad,PrecioUnitario,Total,FechaVenta,UsuarioId)
                VALUES (@huevo,@cliente,@cantidad,@precio,@total,@fecha,@usuario)";
            using var cmd = new SQLiteCommand(sql, conn);
            cmd.Parameters.AddWithValue("@huevo", huevoId);
            cmd.Parameters.AddWithValue("@cliente", cliente);
            cmd.Parameters.AddWithValue("@cantidad", cantidad);
            cmd.Parameters.AddWithValue("@precio", precioUnitario);
            cmd.Parameters.AddWithValue("@total", total);
            cmd.Parameters.AddWithValue("@fecha", DateTime.Now);
            cmd.Parameters.AddWithValue("@usuario",
                AuthenticationService.UsuarioActual?.Id > 0
                    ? (object)AuthenticationService.UsuarioActual.Id : DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        private void RegistrarDanadoDB(int huevoId, int cantidad,
                                       string motivo, string observaciones)
        {
            using var conn = DatabaseHelper.GetConnection();
            conn.Open();
            using (var p = new SQLiteCommand("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;", conn))
                p.ExecuteNonQuery();

            const string sql = @"
                INSERT INTO HuevosDanados
                    (HuevoId,Cantidad,Motivo,FechaRegistro,Observaciones,UsuarioId)
                VALUES (@huevo,@cantidad,@motivo,@fecha,@obs,@usuario)";
            using var cmd = new SQLiteCommand(sql, conn);
            cmd.Parameters.AddWithValue("@huevo", huevoId);
            cmd.Parameters.AddWithValue("@cantidad", cantidad);
            cmd.Parameters.AddWithValue("@motivo", motivo);
            cmd.Parameters.AddWithValue("@fecha", DateTime.Now);
            cmd.Parameters.AddWithValue("@obs", observaciones ?? "");
            cmd.Parameters.AddWithValue("@usuario",
                AuthenticationService.UsuarioActual?.Id > 0
                    ? (object)AuthenticationService.UsuarioActual.Id : DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        // ════════════════════════════════════════════════════════════════════
        //  ESTADÍSTICAS
        // ════════════════════════════════════════════════════════════════════
        private void ActualizarEstadisticas()
        {
            txtTotalInventario.Text = inventario.Sum(h => h.Cantidad).ToString();
            txtVendidosHoy.Text = vendidos
                .Where(v => v.FechaVenta.Date == DateTime.Today)
                .Sum(v => v.Cantidad).ToString();
            txtDanados.Text = danados.Sum(d => d.Cantidad).ToString();

            if (inventario.Any())
            {
                txtTipoComun.Text = inventario
                    .GroupBy(h => h.Tipo)
                    .OrderByDescending(g => g.Sum(h => h.Cantidad))
                    .First().Key;
                txtPesoPromedio.Text = $"{inventario.Average(h => h.PesoPromedio):F1}g";
            }
        }

        private void ActualizarTotales()
        {
            txtTotalJumbo.Text = $"Jumbo: {inventario.Where(h => h.Tipo == "Jumbo").Sum(h => h.Cantidad)}";
            txtTotalAAA.Text = $"AAA: {inventario.Where(h => h.Tipo == "AAA").Sum(h => h.Cantidad)}";
            txtTotalAA.Text = $"AA: {inventario.Where(h => h.Tipo == "AA").Sum(h => h.Cantidad)}";
            txtTotalA.Text = $"A: {inventario.Where(h => h.Tipo == "A").Sum(h => h.Cantidad)}";
            txtTotalB.Text = $"B: {inventario.Where(h => h.Tipo == "B").Sum(h => h.Cantidad)}";
            txtTotalC.Text = $"C: {inventario.Where(h => h.Tipo == "C").Sum(h => h.Cantidad)}";

            int tGeneral = inventario.Sum(h => h.Cantidad);
            int tVCant = vendidos.Sum(v => v.Cantidad);
            double tVValor = vendidos.Sum(v => v.Total);
            int tDCant = danados.Sum(d => d.Cantidad);
            int tTotal = tGeneral + tVCant + tDCant;
            double pct = tTotal > 0 ? tDCant * 100.0 / tTotal : 0;

            txtTotalGeneral.Text = $"Total General: {tGeneral} huevos";
            txtTotalVendidosCantidad.Text = $"{tVCant} huevos";
            txtTotalVendidosValor.Text = $"Total: ${tVValor:F2}";
            txtTotalDanados.Text = $"{tDCant} huevos";
            txtPorcentajeDanados.Text = $"({pct:F1}% del total)";
        }

        private void ActualizarProduccionPorGalpon()
        {
            produccionPorGalpon.Clear();
            var todos = inventario
                .Select(h => new { h.LoteAvesId, h.LoteAvesCodigo, h.Tipo, h.Cantidad, Peso = h.PesoPromedio })
                .Concat(vendidos.Select(v => new
                {
                    LoteAvesId = lotesAves.FirstOrDefault(l => l.Codigo == v.LoteAvesCodigo)?.Id ?? 0,
                    LoteAvesCodigo = v.LoteAvesCodigo,
                    v.Tipo,
                    v.Cantidad,
                    Peso = 0.0
                }))
                .Concat(danados.Select(d => new
                {
                    LoteAvesId = lotesAves.FirstOrDefault(l => l.Codigo == d.LoteAvesCodigo)?.Id ?? 0,
                    LoteAvesCodigo = d.LoteAvesCodigo,
                    d.Tipo,
                    d.Cantidad,
                    Peso = 0.0
                }));

            foreach (var g in todos.GroupBy(h => h.LoteAvesCodigo)
                                   .OrderByDescending(g => g.Sum(h => h.Cantidad)))
            {
                var lote = lotesAves.FirstOrDefault(l => l.Codigo == g.Key);
                produccionPorGalpon.Add(new ProduccionGalpon
                {
                    CodigoLote = g.Key,
                    Raza = lote?.Raza ?? "Desconocido",
                    TotalHuevos = g.Sum(h => h.Cantidad),
                    CantidadJumbo = g.Where(h => h.Tipo == "Jumbo").Sum(h => h.Cantidad),
                    CantidadAAA = g.Where(h => h.Tipo == "AAA").Sum(h => h.Cantidad),
                    CantidadAA = g.Where(h => h.Tipo == "AA").Sum(h => h.Cantidad),
                    CantidadA = g.Where(h => h.Tipo == "A").Sum(h => h.Cantidad),
                    CantidadB = g.Where(h => h.Tipo == "B").Sum(h => h.Cantidad),
                    CantidadC = g.Where(h => h.Tipo == "C").Sum(h => h.Cantidad),
                    PesoPromedio = g.Where(h => h.Peso > 0).Any()
                                    ? g.Where(h => h.Peso > 0).Average(h => h.Peso) : 0
                });
            }
        }

        // ════════════════════════════════════════════════════════════════════
        //  HISTORIAL EN MEMORIA
        // ════════════════════════════════════════════════════════════════════
        private void RegistrarHistorialEnMemoria(string accion, string tipo,
                                                  int cantidad, string detalles)
        {
            historial.Insert(0, new HistorialMovimiento
            {
                Id = historial.Count > 0 ? historial.Max(h => h.Id) + 1 : 1,
                Fecha = DateTime.Now,
                Accion = accion,
                Tipo = tipo,
                Cantidad = cantidad,
                Usuario = AuthenticationService.UsuarioActual?.Nombre ?? "Sistema",
                Detalles = detalles
            });
            while (historial.Count > 500)
                historial.RemoveAt(historial.Count - 1);
        }

        // ════════════════════════════════════════════════════════════════════
        //  FILTROS
        // ════════════════════════════════════════════════════════════════════
        private void TxtBuscar_TextChanged(object sender, TextChangedEventArgs e)
            => AplicarFiltrosInventario();
        private void CmbFiltro_SelectionChanged(object sender, SelectionChangedEventArgs e)
            => AplicarFiltrosInventario();
        private void DpFiltroFecha_SelectedDateChanged(object sender, SelectionChangedEventArgs e)
            => AplicarFiltrosInventario();

        private void AplicarFiltrosInventario()
        {
            if (dgInventario == null) return;
            var vista = inventario.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(txtBuscarInventario?.Text))
            {
                string b = txtBuscarInventario.Text.ToLower();
                vista = vista.Where(h =>
                    h.Tipo.ToLower().Contains(b) ||
                    h.Lote.ToLower().Contains(b) ||
                    h.LoteAvesCodigo.ToLower().Contains(b));
            }
            if (cmbFiltroTipo?.SelectedIndex > 0)
            {
                string tipo = (cmbFiltroTipo.SelectedItem as ComboBoxItem)?.Content.ToString();
                vista = vista.Where(h => h.Tipo == tipo);
            }
            if (dpFiltroFecha?.SelectedDate.HasValue == true)
            {
                var fecha = dpFiltroFecha.SelectedDate.Value;
                vista = vista.Where(h => h.FechaIngreso.Date == fecha.Date);
            }
            dgInventario.ItemsSource = vista.ToList();
        }

        private void TxtBuscarVendidos_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (dgVendidos == null) return;
            var vista = vendidos.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(txtBuscarVendidos?.Text))
            {
                string b = txtBuscarVendidos.Text.ToLower();
                vista = vista.Where(v =>
                    v.Tipo.ToLower().Contains(b) ||
                    v.Cliente.ToLower().Contains(b) ||
                    v.LoteAvesCodigo.ToLower().Contains(b));
            }
            dgVendidos.ItemsSource = vista.ToList();
        }

        private void TxtBuscarDanados_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (dgDanados == null) return;
            var vista = danados.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(txtBuscarDanados?.Text))
            {
                string b = txtBuscarDanados.Text.ToLower();
                vista = vista.Where(d =>
                    d.Tipo.ToLower().Contains(b) ||
                    d.Motivo.ToLower().Contains(b) ||
                    d.LoteAvesCodigo.ToLower().Contains(b));
            }
            dgDanados.ItemsSource = vista.ToList();
        }

        private void NumericTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !System.Text.RegularExpressions.Regex.IsMatch(e.Text, @"^[0-9.]+$");
        }
    }

    // ════════════════════════════════════════════════════════════════════════════
    //  MODELOS
    // ════════════════════════════════════════════════════════════════════════════
    public class HuevoInventario : INotifyPropertyChanged
    {
        private int id; private string tipo; private int cantidad;
        private double pesoPromedio; private DateTime fechaIngreso;
        private string lote; private int loteAvesId; private string loteAvesCodigo;

        public int Id { get => id; set { id = value; OnPropertyChanged(nameof(Id)); } }
        public string Tipo { get => tipo; set { tipo = value; OnPropertyChanged(nameof(Tipo)); } }
        public int Cantidad { get => cantidad; set { cantidad = value; OnPropertyChanged(nameof(Cantidad)); } }
        public double PesoPromedio { get => pesoPromedio; set { pesoPromedio = value; OnPropertyChanged(nameof(PesoPromedio)); } }
        public DateTime FechaIngreso { get => fechaIngreso; set { fechaIngreso = value; OnPropertyChanged(nameof(FechaIngreso)); } }
        public string Lote { get => lote; set { lote = value; OnPropertyChanged(nameof(Lote)); } }
        public int LoteAvesId { get => loteAvesId; set { loteAvesId = value; OnPropertyChanged(nameof(LoteAvesId)); } }
        public string LoteAvesCodigo { get => loteAvesCodigo; set { loteAvesCodigo = value; OnPropertyChanged(nameof(LoteAvesCodigo)); } }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string p) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }

    public class HuevoVendido
    {
        public int Id { get; set; }
        public string Tipo { get; set; }
        public int Cantidad { get; set; }
        public double PrecioUnitario { get; set; }
        public double Total { get; set; }
        public DateTime FechaVenta { get; set; }
        public string Cliente { get; set; }
        public string LoteAvesCodigo { get; set; }
    }

    public class HuevoDanado
    {
        public int Id { get; set; }
        public string Tipo { get; set; }
        public int Cantidad { get; set; }
        public string Motivo { get; set; }
        public DateTime FechaRegistro { get; set; }
        public string Observaciones { get; set; }
        public string LoteAvesCodigo { get; set; }
    }

    public class HistorialMovimiento
    {
        public int Id { get; set; }
        public DateTime Fecha { get; set; }
        public string Accion { get; set; }
        public string Tipo { get; set; }
        public int Cantidad { get; set; }
        public string Usuario { get; set; }
        public string Detalles { get; set; }
    }

    public class LoteAves
    {
        public int Id { get; set; }
        public string Codigo { get; set; }
        public string Raza { get; set; }
        public int CantidadAves { get; set; }
        public int EdadSemanas { get; set; }
        public DateTime FechaIngreso { get; set; }
        public string Estado { get; set; }
    }

    public class ProduccionGalpon
    {
        public string CodigoLote { get; set; }
        public string Raza { get; set; }
        public int TotalHuevos { get; set; }
        public int CantidadJumbo { get; set; }
        public int CantidadAAA { get; set; }
        public int CantidadAA { get; set; }
        public int CantidadA { get; set; }
        public int CantidadB { get; set; }
        public int CantidadC { get; set; }
        public double PesoPromedio { get; set; }
    }
}