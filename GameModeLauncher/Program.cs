using System.Diagnostics;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        try
        {
            var root = AppContext.BaseDirectory;
            PromotePendingUpdate(root);
            var pointer = Path.Combine(root, "current.txt");
            var relativeTarget = File.ReadAllText(pointer).Trim();
            var target = Path.GetFullPath(Path.Combine(root, relativeTarget));
            if (!target.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) || !File.Exists(target))
                throw new FileNotFoundException("The current Game Mode release was not found.", target);
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Game Mode launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void PromotePendingUpdate(string root)
    {
        var pending = Path.Combine(root, "publish-update");
        if (!Directory.Exists(pending)) return;
        var current = Path.Combine(root, "publish");
        Directory.CreateDirectory(current);
        foreach (var source in Directory.GetFiles(pending))
        {
            var destination = Path.Combine(current, Path.GetFileName(source));
            File.Copy(source, destination, true);
        }
        Directory.Delete(pending, true);
    }
}
