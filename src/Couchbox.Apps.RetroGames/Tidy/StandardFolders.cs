namespace Couchbox.Launcher.Apps;

public enum StandardFoldersOutcome
{
    /// <summary>Some folders are missing and can be made (preview), or were made now (Proceed).</summary>
    Ready,

    /// <summary>Both folders are already there (in any capitals), so there is nothing to create.</summary>
    NothingToCreate,

    /// <summary>No ROMs folder is chosen yet.</summary>
    NoRomsFolder,

    /// <summary>The ROMs folder is read-only, so nothing can be made in it.</summary>
    ReadOnly,

    /// <summary>The share did not answer or the folder could not be written.</summary>
    Unreachable,
}

/// <summary>One starter folder and whether it is already inside the ROMs folder.</summary>
public sealed record StandardFolderState(string Name, bool Exists)
{
    public string Text => Name + " — " + (Exists ? "already exists" : "missing, will create");
}

/// <summary>What looking at the ROMs folder found (step 1 of "Set up library folders"). Nothing has been made.</summary>
public sealed record StandardFoldersPreview(StandardFoldersOutcome Outcome, IReadOnlyList<StandardFolderState> Folders)
{
    /// <summary>Proceed has something to do.</summary>
    public bool CanProceed => Outcome == StandardFoldersOutcome.Ready;

    public bool IsProblem => Outcome is StandardFoldersOutcome.NoRomsFolder or StandardFoldersOutcome.ReadOnly or StandardFoldersOutcome.Unreachable;

    /// <summary>The plain sentence under the list (or alone when there is no list).</summary>
    public string Text => Outcome switch
    {
        StandardFoldersOutcome.Ready => "Press Proceed to create the missing folders.",
        StandardFoldersOutcome.NothingToCreate => StandardFolders.AllExistText,
        StandardFoldersOutcome.NoRomsFolder => StandardFolders.NoRomsText,
        StandardFoldersOutcome.ReadOnly => StandardFolders.ReadOnlyText,
        _ => StandardFolders.UnreachableText,
    };
}

/// <summary>What Proceed did, with the plain sentence to show.</summary>
public sealed record StandardFoldersResult(StandardFoldersOutcome Outcome, IReadOnlyList<string> Created)
{
    public string Text => Outcome switch
    {
        StandardFoldersOutcome.Ready => "Created " + string.Join(" and ", Created) + ".",
        StandardFoldersOutcome.NothingToCreate => StandardFolders.AllExistText,
        StandardFoldersOutcome.NoRomsFolder => StandardFolders.NoRomsText,
        StandardFoldersOutcome.ReadOnly => StandardFolders.ReadOnlyText,
        _ => StandardFolders.UnreachableText,
    };

    public bool IsProblem => Outcome is StandardFoldersOutcome.NoRomsFolder or StandardFoldersOutcome.ReadOnly or StandardFoldersOutcome.Unreachable;
}

/// <summary>
/// The "Set up library folders" button (TV and web), in two steps. <see cref="PreviewAsync"/> only looks and says, for <c>Import</c> and
/// <c>Needs attention</c>, whether each is already inside the chosen ROMs folder or would be created; it makes nothing. <see cref="CreateAsync"/>
/// (Proceed) makes only the missing ones. Nothing calls either by itself: not saving a ROMs folder, not starting Retro Games. A folder that is
/// already there in any capitals counts and is never touched or doubled. Only ever inside the chosen ROMs folder (never the box's own games
/// folder). A read-only share, a refused write or a share that does not answer gives a plain sentence; nothing is thrown.
/// </summary>
public sealed class StandardFolders(ITidyRootSource roots)
{
    public const string AllExistText = "All the library folders already exist. There is nothing to create.";
    public const string NoRomsText = "Choose a ROMs folder first.";
    public const string ReadOnlyText = "This ROMs folder is read-only, so Couchbox can't make folders in it.";
    public const string UnreachableText = "Couldn't reach the ROMs folder. Check that it is turned on and try again.";
    public const string ButtonText = "Set up library folders";
    public const string ProceedText = "Proceed";
    public const string CancelText = "Cancel";
    public const string CloseText = "Close";

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(8);

    public static readonly string[] Names = [TidyNames.ImportFolder, TidyNames.NeedsAttentionFolder];

    /// <summary>Step 1: looks at the saved ROMs folder and says what Proceed would do. Creates nothing. Never throws.</summary>
    public async Task<StandardFoldersPreview> PreviewAsync(CancellationToken ct = default)
    {
        var (outcome, root, folders) = await LookAsync(ct);
        if (root is null)
        {
            return new(outcome, folders);
        }

        if (folders.All(f => f.Exists))
        {
            return new(StandardFoldersOutcome.NothingToCreate, folders);
        }

        return new(root.Writable ? StandardFoldersOutcome.Ready : StandardFoldersOutcome.ReadOnly, folders);
    }

    /// <summary>Step 2 (Proceed): makes only the missing folders inside the saved ROMs folder. Never throws.</summary>
    public async Task<StandardFoldersResult> CreateAsync(CancellationToken ct = default)
    {
        try
        {
            var (outcome, root, folders) = await LookAsync(ct);
            if (root is null)
            {
                return new(outcome, []);
            }

            if (folders.All(f => f.Exists))
            {
                return new(StandardFoldersOutcome.NothingToCreate, []);
            }

            if (!root.Writable)
            {
                return new(StandardFoldersOutcome.ReadOnly, []);
            }

            var (done, result) = await RomsPath.LookAsync(() => EnsureIn(root.Path), Timeout, ct);
            if (!done)
            {
                return new(StandardFoldersOutcome.Unreachable, []);
            }

            if (result.Failure is { } failure)
            {
                return new(failure, result.Created);
            }

            return new(result.Created.Count > 0 ? StandardFoldersOutcome.Ready : StandardFoldersOutcome.NothingToCreate, result.Created);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
        {
            return new(StandardFoldersOutcome.Unreachable, []);
        }
    }

    // The ROMs folder (null with the reason when there is none or it can't be seen) and the state of each starter folder. Never writes.
    private async Task<(StandardFoldersOutcome Outcome, TidyRoot? Root, IReadOnlyList<StandardFolderState> Folders)> LookAsync(CancellationToken ct)
    {
        try
        {
            var root = (await roots.ListAsync(ct)).FirstOrDefault(r => !r.IsBox);
            if (root is null)
            {
                return (StandardFoldersOutcome.NoRomsFolder, null, []);
            }

            if (root.Offline)
            {
                return (StandardFoldersOutcome.Unreachable, null, []);
            }

            var (seen, states) = await RomsPath.LookAsync(() => StatesIn(root.Path), Timeout, ct);
            return seen && states is not null ? (StandardFoldersOutcome.Ready, root, states) : (StandardFoldersOutcome.Unreachable, null, []);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
        {
            return (StandardFoldersOutcome.Unreachable, null, []);
        }
    }

    // Null when the ROMs folder is not there.
    private static List<StandardFolderState>? StatesIn(string romsPath) =>
        Directory.Exists(romsPath) ? [.. Names.Select(n => new StandardFolderState(n, TidyPlanner.FindTop(romsPath, n) is not null))] : null;

    /// <summary>Makes each missing folder directly inside <paramref name="romsPath"/>.</summary>
    public static (List<string> Created, StandardFoldersOutcome? Failure) EnsureIn(string romsPath)
    {
        var created = new List<string>();
        if (!Directory.Exists(romsPath))
        {
            return (created, StandardFoldersOutcome.Unreachable);
        }

        foreach (var name in Names)
        {
            if (TidyPlanner.FindTop(romsPath, name) is not null)
            {
                continue;
            }

            try
            {
                Directory.CreateDirectory(Path.Combine(romsPath, name));
                created.Add(name);
            }
            catch (UnauthorizedAccessException)
            {
                return (created, StandardFoldersOutcome.ReadOnly);
            }
            catch (IOException)
            {
                return (created, StandardFoldersOutcome.Unreachable);
            }
        }

        return (created, null);
    }
}
