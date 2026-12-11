using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Xml.Linq;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

/// <summary>Displays the shared ladder renderer's geometry in WPF. Only its drawing primitives are interpreted.</summary>
public sealed class ProjectLadderDiagram : Panel
{
    public ProjectLadderDiagram()
    {
        Width = Height = 0;
        SetResourceReference(BackgroundProperty, "Primer.card");
        DataContextChanged += (_, e) => Draw(e.NewValue as ProjectLadderNetwork);
    }

    private sealed record Anchor(double X, double Baseline, string Alignment);

    private void Draw(ProjectLadderNetwork? network)
    {
        Children.Clear();
        if (network?.Diagram is not { } svg) { Width = Height = 0; return; }
        // Primitives are drawn unscaled in viewBox coordinates; labels beside a compact rail extend past its width.
        var view = ((string)svg.Attribute("viewBox")!).Split(' ');
        Width = double.Parse(view[2], CultureInfo.InvariantCulture);
        Height = double.Parse(view[3], CultureInfo.InvariantCulture);
        foreach (var element in svg.Descendants())
        {
            string kind = (string?)element.Attribute("class") ?? "";
            switch (element.Name.LocalName)
            {
                case "path":
                    AddShape(Geometry.Parse((string)element.Attribute("d")!), kind, null);
                    break;
                case "rect":
                    var bounds = new Rect(Position(element), new Size((double)element.Attribute("width")!, (double)element.Attribute("height")!));
                    double radius = (double?)element.Attribute("rx") ?? 0;
                    AddShape(new RectangleGeometry(bounds, radius, radius), kind, kind == "finding" ? "Primer.warnBg" : "Primer.card");
                    break;
                case "circle":
                    double r = (double)element.Attribute("r")!;
                    var center = new Point((double)element.Attribute("cx")!, (double)element.Attribute("cy")!);
                    AddShape(new EllipseGeometry(center, r, r), kind, kind == "finding" ? "Primer.warn" : "Primer.text");
                    break;
                case "text":
                    AddLabel(element, kind, network);
                    break;
            }
        }
        AutomationProperties.SetName(this, network.NumberLabel + " " + network.Title);
    }

    private static Point Position(XElement element) => new((double)element.Attribute("x")!, (double)element.Attribute("y")!);

    private void AddShape(Geometry geometry, string kind, string? fill)
    {
        geometry.Freeze();
        var path = new Path { Data = geometry, StrokeThickness = kind is "symbol" or "power-rail" ? 2 : 1.4 };
        path.SetResourceReference(Shape.StrokeProperty, kind == "finding" ? "Primer.warn" : "Primer.text");
        if (fill != null) path.SetResourceReference(Shape.FillProperty, fill);
        Children.Add(path);
    }

    private void AddLabel(XElement element, string kind, ProjectLadderNetwork network)
    {
        var point = Position(element);
        string anchor = (string?)element.Attribute("text-anchor") ?? "start";
        string tip = element.Value;
        if (network.TagLabel(kind, tip) is string other)
            tip += " · " + other;
        void Line(string value, double x)
        {
            var label = new TextBlock
            {
                Text = value, FontWeight = kind is "instruction-name" or "symbol-mark" ? FontWeights.SemiBold : FontWeights.Normal,
                Tag = new Anchor(x, point.Y, anchor), ToolTip = tip
            };
            label.SetResourceReference(TextBlock.FontFamilyProperty, "Ui.FontMono");
            label.SetResourceReference(TextBlock.FontSizeProperty, "Ui.FontSize.12");
            label.SetResourceReference(TextBlock.ForegroundProperty, kind switch
            {
                "operand" or "pin-value" or "compare-operand" => "Primer.accent",
                "symbol-comment" or "instruction-type" => "Primer.textMuted",
                _ => "Primer.text"
            });
            Children.Add(label);
        }
        if (!element.HasElements) { Line(element.Value, point.X); return; }
        foreach (var span in element.Elements().Where(e => e.Name.LocalName == "tspan"))
        {
            point.Y += (double?)span.Attribute("dy") ?? 0;
            Line(span.Value, (double?)span.Attribute("x") ?? point.X);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var natural = new Size(double.PositiveInfinity, double.PositiveInfinity);
        foreach (UIElement child in Children) child.Measure(natural);
        return new Size(Width, Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (UIElement child in Children)
        {
            if (child is TextBlock { Tag: Anchor at } label)
            {
                double width = label.DesiredSize.Width;
                double offset = at.Alignment == "end" ? width : at.Alignment == "middle" ? width / 2 : 0;
                double baseline = double.IsNaN(label.BaselineOffset) ? label.FontFamily.Baseline * label.FontSize : label.BaselineOffset;
                label.Arrange(new Rect(new Point(at.X - offset, at.Baseline - baseline), label.DesiredSize));
            }
            else child.Arrange(new Rect(finalSize));
        }
        return finalSize;
    }
}
