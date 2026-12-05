using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Hexa.Services;

/// <summary>
/// パスだけを持つ IStorageItem。ドラッグを始めるときに StorageFile を非同期で取りに行かずに済むよう、
/// ドラッグのデータにはこれを入れる (受け取る側には CF_HDROP としてパスが渡る)。
/// パス以外を求められたときだけ、本物の StorageFile / StorageFolder を取りに行く。
/// </summary>
internal sealed partial class PathStorageItem(string path, bool isFolder) : IStorageItem
{
    public string Path { get; } = path;

    public string Name =>
        System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path)) is { Length: > 0 } name ? name : Path;

    public Windows.Storage.FileAttributes Attributes =>
        isFolder ? Windows.Storage.FileAttributes.Directory : Windows.Storage.FileAttributes.Normal;

    public DateTimeOffset DateCreated
    {
        get
        {
            try { return isFolder ? Directory.GetCreationTime(Path) : File.GetCreationTime(Path); }
            catch (Exception) { return default; }
        }
    }

    public bool IsOfType(StorageItemTypes type) => type == (isFolder ? StorageItemTypes.Folder : StorageItemTypes.File);

    async Task<IStorageItem> RealAsync() => isFolder
        ? await StorageFolder.GetFolderFromPathAsync(Path)
        : await StorageFile.GetFileFromPathAsync(Path);

    public IAsyncAction RenameAsync(string desiredName) =>
        Task.Run(async () => await (await RealAsync()).RenameAsync(desiredName)).AsAsyncAction();

    public IAsyncAction RenameAsync(string desiredName, NameCollisionOption option) =>
        Task.Run(async () => await (await RealAsync()).RenameAsync(desiredName, option)).AsAsyncAction();

    public IAsyncAction DeleteAsync() =>
        Task.Run(async () => await (await RealAsync()).DeleteAsync()).AsAsyncAction();

    public IAsyncAction DeleteAsync(StorageDeleteOption option) =>
        Task.Run(async () => await (await RealAsync()).DeleteAsync(option)).AsAsyncAction();

    public IAsyncOperation<BasicProperties> GetBasicPropertiesAsync() =>
        Task.Run(async () => await (await RealAsync()).GetBasicPropertiesAsync()).AsAsyncOperation();
}
