namespace Atria.Infrastructure.Persistence;

internal interface IStoragePathPolicy
{
    string ResolveOriginalDirectory(string path);
    string ResolveWritableDirectory(string path);
    void EnsureUserDataRoot(string userDataRoot, string originalResourceRoot);
    void EnsureSaveDirectory(string directory, string originalDirectory);
    void EnsureSaveFile(string path);
    void EnsureSettingsDirectory(string directory, string originalDirectory);
    void EnsureSettingsFile(string path);
    void EnsureControlProfileDirectory(string directory);
    void EnsureControlProfileFile(string path);
    void EnsureControlProfileReadPath(string path);
    void EnsureProfilePath(string path);
}

internal sealed class DesktopStoragePathPolicy : IStoragePathPolicy
{
    public string ResolveOriginalDirectory(string path) => ResolveDirectory(Path.GetFullPath(path));

    public string ResolveWritableDirectory(string path) => ResolveDirectory(Path.GetFullPath(path));

    public void EnsureUserDataRoot(string userDataRoot, string originalResourceRoot)
    {
        string writable = ResolveWritableDirectory(userDataRoot);
        string original = ResolveOriginalDirectory(originalResourceRoot);
        if (IsSameOrDescendant(writable, original))
        {
            throw new InvalidOperationException("User data cannot be inside the original resource directory.");
        }
    }

    public void EnsureSaveDirectory(string directory, string originalDirectory)
    {
        string resolved = ResolveWritableDirectory(directory);
        if (IsSameOrDescendant(resolved, originalDirectory))
        {
            throw new InvalidOperationException("Save output cannot be the original resource directory or any child directory.");
        }
    }

    public void EnsureSaveFile(string path) { }

    public void EnsureSettingsFile(string path) { }

    public void EnsureSettingsDirectory(string directory, string originalDirectory)
    {
        string target = WithSeparator(Path.GetFullPath(directory));
        string originals = WithSeparator(Path.GetFullPath(originalDirectory));
        if (target.StartsWith(originals, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Settings output is inside original resources.");
        }

        for (DirectoryInfo? part = new(directory); part is not null; part = part.Parent)
        {
            if (part.Exists && (part.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Settings output contains a redirected directory.");
            }
        }
    }

    public void EnsureControlProfileDirectory(string directory)
    {
        for (var part = new DirectoryInfo(directory); part is not null; part = part.Parent)
        {
            if (part.Exists && (part.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Redirected controls directory.");
            }
        }
    }

    public void EnsureControlProfileFile(string path)
    {
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("Redirected controls file.");
        }
    }

    public void EnsureControlProfileReadPath(string path) { }

    public void EnsureProfilePath(string path) { }

    private static string ResolveDirectory(string path)
    {
        string current = Path.GetPathRoot(path) ?? throw new InvalidDataException("Save path has no root.");
        foreach (string part in path[current.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (part.Length == 0)
            {
                continue;
            }

            current = Path.Combine(current, part);
            var info = new DirectoryInfo(current);
            if (info.LinkTarget is not null)
            {
                var target = info.ResolveLinkTarget(true) ?? throw new InvalidDataException("Save path link cannot be resolved.");
                current = target.FullName;
            }
        }

        return Path.GetFullPath(current).TrimEnd(Path.DirectorySeparatorChar);
    }

    private static string WithSeparator(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

    private static bool IsSameOrDescendant(string path, string root) =>
        string.Equals(path, root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(WithSeparator(root), StringComparison.OrdinalIgnoreCase);
}

internal sealed class XboxSandboxStoragePathPolicy : IStoragePathPolicy
{
    private readonly string packageRoot;
    private readonly string localStateRoot;
    private readonly Func<string, FileAttributes> getAttributes;

    public XboxSandboxStoragePathPolicy(string packageRoot, string localStateRoot,
        Func<string, FileAttributes>? getAttributes = null)
    {
        this.packageRoot = Normalize(packageRoot);
        this.localStateRoot = Normalize(localStateRoot);
        this.getAttributes = getAttributes ?? File.GetAttributes;
        if (IsSameOrDescendant(this.packageRoot, this.localStateRoot)
            || IsSameOrDescendant(this.localStateRoot, this.packageRoot))
        {
            throw new InvalidDataException("Trusted package and app-local directories overlap.");
        }
    }

    public string ResolveOriginalDirectory(string path)
    {
        string full = Normalize(path);
        if (!IsStrictDescendant(full, packageRoot))
        {
            throw new InvalidDataException("Original save resources are outside the trusted package directory.");
        }

        return full;
    }

    public string ResolveWritableDirectory(string path)
    {
        string full = Normalize(path);
        EnsureWritableDescendant(full);
        return full;
    }

    public void EnsureUserDataRoot(string userDataRoot, string originalResourceRoot)
    {
        _ = ResolveOriginalDirectory(originalResourceRoot);
        EnsureWritableRootOrDescendant(userDataRoot);
    }

    public void EnsureSaveDirectory(string directory, string originalDirectory) => _ = ResolveWritableDirectory(directory);

    public void EnsureSaveFile(string path) => EnsureWritableDescendant(path);

    public void EnsureSettingsDirectory(string directory, string originalDirectory) => _ = ResolveWritableDirectory(directory);

    public void EnsureSettingsFile(string path) => EnsureWritableDescendant(path);

    public void EnsureControlProfileDirectory(string directory) => _ = ResolveWritableDirectory(directory);

    public void EnsureControlProfileFile(string path) => EnsureWritableDescendant(path);

    public void EnsureControlProfileReadPath(string path) => EnsureWritableDescendant(path);

    public void EnsureProfilePath(string path) => EnsureWritableRootOrDescendant(path);

    private void EnsureWritableDescendant(string path)
    {
        string full = Normalize(path);
        if (!IsStrictDescendant(full, localStateRoot))
        {
            throw new InvalidOperationException("Persistent output is outside the trusted app-local directory.");
        }

        EnsureDescendantsAreNotRedirected(full, localStateRoot);
    }

    private void EnsureWritableRootOrDescendant(string path)
    {
        string full = Normalize(path);
        if (!string.Equals(full, localStateRoot, StringComparison.OrdinalIgnoreCase)
            && !IsStrictDescendant(full, localStateRoot))
        {
            throw new InvalidOperationException("Persistent output is outside the trusted app-local directory.");
        }

        EnsureDescendantsAreNotRedirected(full, localStateRoot);
    }

    private void EnsureDescendantsAreNotRedirected(string full, string trustedRoot)
    {
        if (string.Equals(full, trustedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string relative = Path.GetRelativePath(trustedRoot, full);
        string current = trustedRoot;
        foreach (string part in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            FileAttributes attributes;
            try
            {
                attributes = getAttributes(current);
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (DirectoryNotFoundException)
            {
                continue;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Redirected app-local persistence path.");
            }
        }
    }

    private static string Normalize(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full) ?? throw new InvalidDataException("Directory path has no root.");
        return full.Length == root.Length ? full : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool IsSameOrDescendant(string path, string root)
    {
        if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsStrictDescendant(string path, string root) =>
        !string.Equals(path, root, StringComparison.OrdinalIgnoreCase) && IsSameOrDescendant(path, root);
}
