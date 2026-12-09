namespace TiaOpenness.Gui.Localization;

internal static partial class Strings
{
    private static (string Key, string En, string Zh)[] LibrariesCatalogue =>
    [
        ("Rail.Libraries", "Libraries", "组件库"),
        ("Shell.Libraries", "Component libraries", "组件库"),
        ("Libraries.Heading", "Component libraries", "组件库"),
        ("Libraries.Packages", "Libraries", "组件库列表"),
        ("Libraries.Cards", "Library blocks", "库块"),
        ("Libraries.EmptyTitle", "No component library yet", "还没有组件库"),
        ("Libraries.EmptyDescription",
            "Import a component library or extract one from exported blocks; its blocks are listed here. The built-in basic package does not count.",
            "导入组件库，或从导出的程序块提炼组件库后，这里会列出组件库及其库块。内置基础包不计在内。"),
    ];
}
