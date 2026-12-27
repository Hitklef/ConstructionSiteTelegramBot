using System.Collections.Concurrent;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Files;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Files;

/// <summary>
/// Where a file goes on Drive (plan/12 §4): <c>&lt;root&gt;/&lt;Модуль&gt;/&lt;Об'єкт код — назва&gt;/&lt;YYYY-MM&gt;/</c>
/// for the files of an object, <c>&lt;root&gt;/&lt;Модуль&gt;/&lt;YYYY-MM&gt;/</c> for a file without one,
/// <c>&lt;root&gt;/Звіти/&lt;Модуль&gt;/&lt;YYYY-MM&gt;/</c> for a rendered report, <c>&lt;root&gt;/Backups/</c> for a backup.
/// Every folder is made once: a name is looked up under its parent before it is created (so a restart, a second
/// container or a folder the owner made by hand never leads to a twin), the ids are kept in memory, and an object's
/// module folder is kept in <c>core.objects.state</c> too, so that a folder the owner renames on Drive keeps
/// receiving the files it always did.
/// </summary>
public sealed partial class FolderResolver(IDrive drive, IObjectDirectory objects, ObjectStateStore objectState, ITexts texts, ILogger<FolderResolver> logger)
{
    /// <summary>The key under the module's part of <c>objects.state</c> that holds the object's folder id.</summary>
    public const string ObjectFolderStateKey = "drive_folder";

    /// <summary>The text key of the folder rendered reports go to.</summary>
    public const string ReportsFolderTextKey = "files.folder.reports";

    /// <summary>The folder of plan/21; named here so both parts agree.</summary>
    public const string BackupsFolder = "Backups";

    private readonly ConcurrentDictionary<string, string> _folders = new(StringComparer.Ordinal);

    /// <summary>The id of the folder <paramref name="file"/> belongs in, making the path as far as needed.</summary>
    public async Task<Result<string>> ResolveAsync(FileRef file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!drive.IsConfigured)
        {
            return new AppError(FileCodes.DriveNotConfigured, ErrorLevel.Notice, "Drive:RootFolderId is empty.");
        }

        string root = drive.RootFolderId;
        if (file.Kind == FileKinds.Backup)
        {
            return await EnsureAsync(root, BackupsFolder, cancellationToken);
        }

        string moduleName = FileNaming.Subject(texts.Resolve(ModuleCodes.NameKey(file.ModuleCode), Languages.Default), 80);
        string month = FileNaming.MonthFolder(file.Date);

        if (FileKinds.IsReport(file.Kind))
        {
            Result<string> reports = await EnsureAsync(root, FileNaming.Subject(texts.Resolve(ReportsFolderTextKey, Languages.Default), 80), cancellationToken);
            if (!reports.IsSuccess)
            {
                return reports;
            }

            Result<string> reportsModule = await EnsureAsync(reports.Value, moduleName, cancellationToken);
            return reportsModule.IsSuccess ? await EnsureAsync(reportsModule.Value, month, cancellationToken) : reportsModule;
        }

        Result<string> module = await EnsureAsync(root, moduleName, cancellationToken);
        if (!module.IsSuccess)
        {
            return module;
        }

        string parent = module.Value;
        if (file.ObjectId is { } objectId && objects.FindById(objectId) is { } constructionObject)
        {
            Result<string> objectFolder = await ObjectFolderAsync(parent, file.ModuleCode, constructionObject, cancellationToken);
            if (!objectFolder.IsSuccess)
            {
                return objectFolder;
            }

            parent = objectFolder.Value;
        }

        return await EnsureAsync(parent, month, cancellationToken);
    }

    /// <summary>The object's folder under the module's: remembered in <c>objects.state</c> the first time it is made or found.</summary>
    private async Task<Result<string>> ObjectFolderAsync(string moduleFolderId, string moduleCode, ObjectInfo constructionObject, CancellationToken cancellationToken)
    {
        string cacheKey = $"{moduleFolderId}\n#{constructionObject.Id}";
        if (_folders.TryGetValue(cacheKey, out string? cached))
        {
            return cached;
        }

        string? remembered = await objectState.GetAsync(constructionObject.Id, moduleCode, ObjectFolderStateKey, cancellationToken);
        if (!string.IsNullOrWhiteSpace(remembered))
        {
            _folders[cacheKey] = remembered;
            return remembered;
        }

        Result<string> made = await EnsureAsync(moduleFolderId, FileNaming.ObjectFolder(constructionObject.Code, constructionObject.Name), cancellationToken);
        if (!made.IsSuccess)
        {
            return made;
        }

        await objectState.SetAsync(constructionObject.Id, moduleCode, ObjectFolderStateKey, made.Value, cancellationToken);
        _folders[cacheKey] = made.Value;
        return made.Value;
    }

    /// <summary>The folder called <paramref name="name"/> under <paramref name="parentId"/>: from memory, from Drive, or made now.</summary>
    private async Task<Result<string>> EnsureAsync(string parentId, string name, CancellationToken cancellationToken)
    {
        string cacheKey = $"{parentId}\n{name}";
        if (_folders.TryGetValue(cacheKey, out string? cached))
        {
            return cached;
        }

        Result<string?> found = await drive.FindFolderAsync(parentId, name, cancellationToken);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        string id;
        if (found.Value is { Length: > 0 } existing)
        {
            id = existing;
        }
        else
        {
            Result<string> created = await drive.CreateFolderAsync(parentId, name, cancellationToken);
            if (!created.IsSuccess)
            {
                return created;
            }

            id = created.Value;
            LogFolderCreated(logger, name, parentId);
        }

        _folders[cacheKey] = id;
        return id;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Drive folder \"{Name}\" created under {ParentId}")]
    private static partial void LogFolderCreated(ILogger logger, string name, string parentId);
}
