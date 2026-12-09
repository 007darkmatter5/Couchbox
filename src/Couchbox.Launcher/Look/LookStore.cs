namespace Couchbox.Launcher.Look;

/// <summary>The picture now in place. <see cref="Version"/> changes whenever the file does.</summary>
public sealed record LookPicture(string Path, string ContentType, string Version);

/// <summary>
/// The one Home background picture on the data partition. Saves and resets run one at a time; a failed save
/// leaves the old picture alone. Paths are never logged.
/// </summary>
public sealed class LookStore
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly LookPaths _paths;
    private readonly TimeSpan _timeout;
    private readonly Func<byte[], LookProcessed> _process;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Counts our own saves: two saves in the same clock tick with the same size must still get different versions.
    private int _saves;

    public LookStore(LookPaths paths)
        : this(paths, DefaultTimeout, BackgroundImage.Process)
    {
    }

    public LookStore(LookPaths paths, TimeSpan timeout, Func<byte[], LookProcessed> process)
    {
        _paths = paths;
        _timeout = timeout;
        _process = process;
    }

    /// <summary>Raised after a save or a reset (and by rotating backgrounds when the picture changes), so Home can notice.</summary>
    public event Action? Changed;

    /// <summary>Rotating backgrounds, when they exist. They show nothing while switched off.</summary>
    public IRotationLook? Rotation { get; set; }

    /// <summary>Tells Home the picture changed without a save: rotating backgrounds call this.</summary>
    public void RaiseChanged() => Changed?.Invoke();

    /// <summary>The rotated picture's credit, or null when the single picture (or none) is what Home shows.</summary>
    public string? Credit => Rotation?.CurrentPicture is null ? null : Rotation.Credit;

    /// <summary>What Home shows: the rotated picture while rotation is on and has one, else the single picture.</summary>
    public LookPicture? Current => Rotation?.CurrentPicture ?? Single;

    /// <summary>The one picture the household chose, or null when there is none (today's plain look). Rotation never touches it.</summary>
    public LookPicture? Single
    {
        get
        {
            foreach (var (file, type) in new[] { (_paths.Jpg, "image/jpeg"), (_paths.Png, "image/png") })
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.Exists)
                    {
                        return new LookPicture(file, type, info.LastWriteTimeUtc.Ticks.ToString("x") + "-" + info.Length.ToString("x") + "-" + Volatile.Read(ref _saves).ToString("x"));
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Treated as no picture.
                }
            }

            return null;
        }
    }

    public async Task<LookFailure> SaveAsync(byte[] bytes)
    {
        await _gate.WaitAsync();
        try
        {
            // Decoding is slow and big: a pool thread, with a limit. On a timeout the work is left to finish
            // by itself and its result is dropped.
            var work = Task.Run(() => _process(bytes));
            var done = await Task.WhenAny(work, Task.Delay(_timeout));
            if (done != work)
            {
                Console.Error.WriteLine("couchbox-look: a picture took too long and was skipped");
                return LookFailure.Unreadable;
            }

            var processed = await work;
            if (!processed.Ok)
            {
                return processed.Failure;
            }

            try
            {
                await Task.Run(() => Write(processed.Bytes!, processed.Extension!));
                Interlocked.Increment(ref _saves);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine("couchbox-look: could not save the picture");
                return LookFailure.CouldNotSave;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The processor is not allowed to throw, but a bad picture must never take the screen down.
            Console.Error.WriteLine("couchbox-look: a picture could not be handled");
            return LookFailure.Unreadable;
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
        return LookFailure.None;
    }

    public async Task ResetAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                DeleteIfThere(_paths.Jpg);
                DeleteIfThere(_paths.Png);
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("couchbox-look: could not remove the picture");
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
    }

    // Temp file in the same folder, then a rename: a reader sees the old picture or the new one, never half.
    private void Write(byte[] bytes, string extension)
    {
        Directory.CreateDirectory(_paths.Directory);
        var target = extension == ".png" ? _paths.Png : _paths.Jpg;
        var other = extension == ".png" ? _paths.Jpg : _paths.Png;
        var temp = Path.Combine(_paths.Directory, "background.tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            DeleteQuietly(temp);
            throw;
        }

        DeleteIfThere(other);
    }

    private static void DeleteIfThere(string file)
    {
        if (File.Exists(file))
        {
            File.Delete(file);
        }
    }

    private static void DeleteQuietly(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing more to do.
        }
    }
}
