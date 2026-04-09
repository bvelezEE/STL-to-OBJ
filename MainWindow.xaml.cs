using HelixToolkit.Wpf;
using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;

namespace STL_To_OBJ
{
    public partial class MainWindow : Window
    {
        // For single-mesh STLs: store the loaded 3D object
        private GeometryModel3D model3D;
        private string modelTag = "part1";  // tag for mapping SVG paths to this 3D object

        public MainWindow()
        {
            InitializeComponent();
        }

        // Triggered when the user clicks "Load STL"
        private async void LoadButton_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog openFileDialog = new()
            {
                Filter = "STL files (*.stl)|*.stl",
                Title = "Select STL to convert"
            };

            if (openFileDialog.ShowDialog() != true) return;

            string stlPath = openFileDialog.FileName;
            string objPath = System.IO.Path.ChangeExtension(stlPath, ".obj");

            // Run conversion and display asynchronously to avoid freezing UI
            await Task.Run(() =>
            {
                Log($"Starting STL -> OBJ conversion for {stlPath}");
                ConvertStlToObj(stlPath, objPath);
                Log($"OBJ conversion complete: {objPath}");

                // Flatten the STL to 2D paths for the left SVG canvas
                Dispatcher.Invoke(() => FlattenStlToCanvas(stlPath));

                // Load OBJ into the 3D viewport with lighting and proper materials
                Dispatcher.Invoke(() => LoadObjIntoViewport(objPath));
            });
        }

        #region STL -> OBJ
        // Converts an STL to an OBJ
        private void ConvertStlToObj(string stlPath, string objPath)
        {
            var stlReader = new StLReader();
            var model = stlReader.Read(stlPath);

            // If STL does not contain normals, create simple flat normals so lighting works
            if (model != null)
            {
                foreach (var geom in GetAllGeometryModels(model))
                {
                    if (geom.Geometry is MeshGeometry3D mesh)
                    {
                        if (mesh.Normals == null || mesh.Normals.Count == 0)
                        {
                            mesh.Normals = new System.Windows.Media.Media3D.Vector3DCollection();
                            for (int i = 0; i < mesh.Positions.Count; i++)
                                mesh.Normals.Add(new Vector3D(0, 0, 1)); // placeholder normals
                        }
                    }
                }
            }

            // Write OBJ file
            using StreamWriter writer = new(objPath, false, Encoding.UTF8);
            writer.WriteLine($"o {modelTag}"); // single object for single-mesh STLs

            foreach (var geom in GetAllGeometryModels(model))
            {
                if (geom.Geometry is MeshGeometry3D mesh)
                {
                    // Write vertices
                    foreach (var v in mesh.Positions)
                        writer.WriteLine($"v {v.X} {v.Y} {v.Z}");

                    // Write faces (triangles)
                    for (int i = 0; i < mesh.TriangleIndices.Count; i += 3)
                        writer.WriteLine($"f {mesh.TriangleIndices[i] + 1} {mesh.TriangleIndices[i + 1] + 1} {mesh.TriangleIndices[i + 2] + 1}");
                }
            }

            Log("STL converted to single-part OBJ.");
        }
        #endregion

        #region Flatten STL -> Canvas
        // Creates a 2D representation (SVG-like) of the 3D mesh
        private void FlattenStlToCanvas(string stlPath)
        {
            var stlReader = new StLReader();
            var model = stlReader.Read(stlPath);
            if (model == null) return;

            SvgCanvas.Children.Clear(); // remove previous paths

            var geomModel = GetAllGeometryModels(model).FirstOrDefault();
            if (geomModel == null) return;

            // Compute 2D bounds
            if (geomModel.Geometry is MeshGeometry3D mesh)
            {
                double minX = mesh.Positions.Min(v => v.X);
                double minY = mesh.Positions.Min(v => v.Y);
                double maxX = mesh.Positions.Max(v => v.X);
                double maxY = mesh.Positions.Max(v => v.Y);

                double width = maxX - minX;
                double height = maxY - minY;
                double scale = Math.Min(SvgCanvas.ActualWidth / width, SvgCanvas.ActualHeight / height) * 0.9;

                // Project 3D points to 2D canvas
                var points2D = mesh.Positions.Select(v =>
                    new System.Windows.Point(
                        (v.X - minX) * scale + SvgCanvas.ActualWidth / 2 - (width * scale) / 2,
                        SvgCanvas.ActualHeight / 2 - ((v.Y - minY) * scale - (height * scale) / 2))
                ).ToList();

                // Compute convex hull to draw outline
                var hull = ConvexHull(points2D);
                if (hull.Count < 3) return;

                var pathFigure = new System.Windows.Media.PathFigure { StartPoint = hull[0], IsClosed = true };
                foreach (var p in hull.Skip(1))
                    pathFigure.Segments.Add(new System.Windows.Media.LineSegment(p, true));

                var pathGeometry = new System.Windows.Media.PathGeometry();
                pathGeometry.Figures.Add(pathFigure);

                // Create a clickable path for highlighting
                var path = new System.Windows.Shapes.Path
                {
                    Stroke = Brushes.Gray,
                    StrokeThickness = 3,
                    Fill = Brushes.Transparent,
                    IsHitTestVisible = true, // required for mouse clicks
                    Data = pathGeometry,
                    Tag = modelTag
                };

                // Clicking the path triggers 3D highlighting
                path.MouseLeftButtonDown += (s, e) => HighlightObject();

                SvgCanvas.Children.Add(path);
            }
        }
        #endregion

        #region Load OBJ + Highlight
        // Loads the OBJ into HelixToolkit 3D viewport
        private void LoadObjIntoViewport(string objPath)
        {
            var reader = new ObjReader();
            Model3D model;

            try
            {
                model = reader.Read(objPath);
            }
            catch (Exception ex)
            {
                Log($"Failed to read OBJ: {ex.Message}");
                return;
            }

            if (model == null)
            {
                Log("OBJ model is null.");
                return;
            }

            // Only handle the first mesh (single-mesh STL)
            model3D = GetAllGeometryModels(model).FirstOrDefault();
            if (model3D == null)
            {
                Log("No geometry found in OBJ.");
                return;
            }

            // Generate normals if missing (required for lighting)
            if (model3D.Geometry is MeshGeometry3D mesh)
            {
                if (mesh.Normals == null || mesh.Normals.Count == 0)
                {
                    mesh.Normals = new System.Windows.Media.Media3D.Vector3DCollection();
                    for (int i = 0; i < mesh.Positions.Count; i++)
                        mesh.Normals.Add(new System.Windows.Media.Media3D.Vector3D(0, 0, 1));
                }
            }

            // Assign gray material for shading
            var grayMaterial = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(180, 180, 180)));
            model3D.Material = grayMaterial;
            model3D.BackMaterial = grayMaterial;

            // Clear viewport and add ambient light
            MyHelixViewport.Children.Clear();
            MyHelixViewport.Children.Add(new ModelVisual3D { Content = model });
            MyHelixViewport.Children.Add(new ModelVisual3D
            {
                Content = new AmbientLight(Colors.White)
            });

            MyHelixViewport.ZoomExtents();

            Log("OBJ loaded and ready with normals and proper lighting.");
        }

        // Highlights the mesh (clicking the SVG triggers this)
        private void HighlightObject()
        {
            if (model3D == null) return;

            var highlight = new DiffuseMaterial(Brushes.LimeGreen);
            model3D.Material = highlight;
            model3D.BackMaterial = highlight;
        }
        #endregion

        #region Helpers
        // Recursively enumerate all GeometryModel3D objects in a Model3D or Model3DGroup
        private IEnumerable<GeometryModel3D> GetAllGeometryModels(Model3D model)
        {
            if (model == null) yield break;

            if (model is GeometryModel3D gm) yield return gm;
            else if (model is Model3DGroup group)
            {
                foreach (var child in group.Children ?? Enumerable.Empty<Model3D>())
                    foreach (var g in GetAllGeometryModels(child))
                        yield return g;
            }
        }

        // Logging helper for UI or console
        private void Log(string message)
        {
            Dispatcher.Invoke(() =>
            {
                if (LogBox != null)
                {
                    LogBox.AppendText($"{DateTime.Now:HH:mm:ss} - {message}{Environment.NewLine}");
                    LogBox.ScrollToEnd();
                }
                else Console.WriteLine(message);
            });
        }

        // Helper for 2D convex hull (flattened outline)
        private double Cross(System.Windows.Point o, System.Windows.Point a, System.Windows.Point b)
            => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

        private List<System.Windows.Point> ConvexHull(List<System.Windows.Point> points)
        {
            if (points.Count <= 3) return new List<System.Windows.Point>(points);
            points.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));

            List<System.Windows.Point> lower = new();
            foreach (var p in points)
            {
                while (lower.Count >= 2 && Cross(lower[^2], lower[^1], p) <= 0) lower.RemoveAt(lower.Count - 1);
                lower.Add(p);
            }

            List<System.Windows.Point> upper = new();
            for (int i = points.Count - 1; i >= 0; i--)
            {
                var p = points[i];
                while (upper.Count >= 2 && Cross(upper[^2], upper[^1], p) <= 0) upper.RemoveAt(upper.Count - 1);
                upper.Add(p);
            }

            lower.RemoveAt(lower.Count - 1);
            upper.RemoveAt(upper.Count - 1);
            lower.AddRange(upper);
            return lower;
        }
        #endregion
    }
}