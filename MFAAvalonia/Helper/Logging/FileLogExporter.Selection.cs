using Avalonia.Platform.Storage;
using MFAAvalonia.Extensions;
using MFAAvalonia.Extensions.MaaFW;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Helper;

public static partial class FileLogExporter
{
    // 获取符合条件的文件（日志+图片）
    private static List<FileInfoEx> GetEligibleFiles(string baseDirectory)
    {
        var eligibleFiles = new List<FileInfoEx>();
        var twoDaysAgo = DateTime.Now.AddDays(-5); // 日期限制：仅保留两天内的文件

        // 1. 获取日志文件（.log 和 .txt）
        var debugDir = Path.Combine(baseDirectory, "debug");
        var logFiles = Directory.Exists(debugDir)
            ? Directory.GetFiles(debugDir, "*.log", SearchOption.AllDirectories)
                .Where(file => !file.Contains(ExcludedFolder, StringComparison.OrdinalIgnoreCase)) // 排除vision路径
            : [];

        var logsDir = Path.Combine(baseDirectory, "logs");
        var txtFiles = Directory.Exists(logsDir)
            ? Directory.GetFiles(logsDir, "*.log", SearchOption.AllDirectories)
            : [];

        // 2. 获取 debug 目录下的图片文件（指定扩展名）
        var imageFiles = Directory.Exists(debugDir)
            ? Directory.GetFiles(debugDir, "*.*", SearchOption.AllDirectories)
                .Where(file =>
                    ImageExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()) && !file.Contains(ExcludedFolder, StringComparison.OrdinalIgnoreCase)) // 排除vision路径
            : [];


        // 合并所有文件并处理
        var allFiles = logFiles.Concat(txtFiles).Concat(imageFiles).Distinct().ToArray();

        foreach (var file in allFiles)
        {
            try
            {
                var fileInfo = new FileInfo(file);

                // 过滤：仅保留两天内修改的文件
                if (fileInfo.LastWriteTime < twoDaysAgo)
                    continue;

                // 计算相对路径（相对于应用基目录）
                var relativePath = (Path.GetDirectoryName(file) ?? string.Empty)
                    .Replace(baseDirectory, "")
                    .TrimStart(Path.DirectorySeparatorChar);

                // 判断是否为图片文件
                var isImage = ImageExtensions.Contains(Path.GetExtension(file).ToLowerInvariant());

                // 日志文件需要计算行数，图片文件无需计算
                var lineCount = isImage ? 0 : CountLines(file);

                eligibleFiles.Add(new FileInfoEx
                {
                    FullName = file,
                    RelativePath = relativePath,
                    LineCount = lineCount,
                    IsImage = isImage
                });
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"处理文件 {file} 时出错: {ex}");
                // 继续处理其他文件
            }
        }

        return eligibleFiles;
    }

    private static List<FileInfoEx> GetEligibleFiles(string baseDirectory, ExportLogPackageOptions options)
    {
        var eligibleFiles = new List<FileInfoEx>();
        var candidateFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var debugDir = Path.Combine(baseDirectory, "debug");
        var logsDir = Path.Combine(baseDirectory, "logs");

        if (options.IncludeMaaLog)
        {
            foreach (var file in GetMaaLogFiles(debugDir))
                candidateFiles.Add(file);
        }

        if (options.IncludeMaaBakLog)
        {
            foreach (var file in GetMaaBakLogFiles(debugDir))
                candidateFiles.Add(file);
        }

        if (options.IncludeGuiLog && Directory.Exists(logsDir))
        {
            foreach (var file in Directory.GetFiles(logsDir, "*.log", SearchOption.AllDirectories))
                candidateFiles.Add(file);
        }

        if (options.IncludeCustomLog)
        {
            foreach (var file in GetCustomLogFiles(baseDirectory))
                candidateFiles.Add(file);
        }

        if (Directory.Exists(debugDir))
        {
            foreach (var file in Directory.GetFiles(debugDir, "*.*", SearchOption.AllDirectories)
                         .Where(IsImageFile))
            {
                if (!ShouldIncludeImage(file, options))
                    continue;

                candidateFiles.Add(file);
            }
        }

        foreach (var file in candidateFiles)
        {
            TryAddEligibleFile(eligibleFiles, baseDirectory, file);
        }

        return eligibleFiles;
    }

    private static IEnumerable<string> GetMaaLogFiles(string debugDir)
    {
        if (!Directory.Exists(debugDir))
            return [];

        var allFiles = Directory.GetFiles(debugDir, "*", SearchOption.AllDirectories);
        var namedMaaLogs = allFiles.Where(file =>
        {
            var fileName = Path.GetFileName(file);
            return fileName.StartsWith("maa.log", StringComparison.OrdinalIgnoreCase)
                   || fileName.StartsWith("maafw.log", StringComparison.OrdinalIgnoreCase);
        });

        if (namedMaaLogs.Any())
            return namedMaaLogs;

        return allFiles.Where(file =>
        {
            var fileName = Path.GetFileName(file);
            return Path.GetExtension(file).Equals(".log", StringComparison.OrdinalIgnoreCase)
                   && !fileName.StartsWith("custom.log", StringComparison.OrdinalIgnoreCase)
                   && !fileName.StartsWith("maa.bak.", StringComparison.OrdinalIgnoreCase)
                   && !fileName.StartsWith("maafw.bak.", StringComparison.OrdinalIgnoreCase)
                   && !IsPathUnderFolder(file, ExcludedFolder);
        });
    }

    private static IEnumerable<string> GetMaaBakLogFiles(string debugDir)
    {
        if (!Directory.Exists(debugDir))
            return [];

        return Directory.GetFiles(debugDir, "*", SearchOption.AllDirectories)
            .Where(file =>
            {
                var fileName = Path.GetFileName(file);

                if (!fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                    return false;

                return fileName.StartsWith("maa.bak.", StringComparison.OrdinalIgnoreCase)
                       || fileName.StartsWith("maafw.bak.", StringComparison.OrdinalIgnoreCase);
            });
    }

    private static IEnumerable<string> GetCustomLogFiles(string baseDirectory)
    {
        if (!Directory.Exists(baseDirectory))
            return [];

        return Directory.GetFiles(baseDirectory, "*", SearchOption.AllDirectories)
            .Where(file => Path.GetFileName(file).StartsWith("custom.log", StringComparison.OrdinalIgnoreCase));
    }

    private static bool ShouldIncludeImage(string file, ExportLogPackageOptions options)
    {
        var category = GetImageCategory(file);
        var fileInfo = new FileInfo(file);
        var now = DateTime.Now;

        return category switch
        {
            ExportImageCategory.OnError => options.IncludeOnErrorImages
                && IsWithinTimeRange(fileInfo.LastWriteTime, options.OnErrorImageTimeRange, now),
            ExportImageCategory.Vision => options.IncludeVisionImages
                && IsWithinTimeRange(fileInfo.LastWriteTime, options.VisionImageTimeRange, now),
            ExportImageCategory.Other => options.IncludeOtherImages
                && IsWithinTimeRange(fileInfo.LastWriteTime, options.OtherImageTimeRange, now),
            _ => false
        };
    }

    private static ExportImageCategory GetImageCategory(string file)
    {
        if (IsPathUnderFolder(file, "on_error"))
            return ExportImageCategory.OnError;

        if (IsPathUnderFolder(file, "vision"))
            return ExportImageCategory.Vision;

        return ExportImageCategory.Other;
    }

    private static bool IsWithinTimeRange(DateTime lastWriteTime, ExportLogTimeRange range, DateTime now)
    {
        var cutoff = range switch
        {
            ExportLogTimeRange.All => (DateTime?)null,
            ExportLogTimeRange.Last24Hours => now.AddDays(-1),
            ExportLogTimeRange.Last3Days => now.AddDays(-3),
            ExportLogTimeRange.Last7Days => now.AddDays(-7),
            _ => null
        };

        return !cutoff.HasValue || lastWriteTime >= cutoff.Value;
    }

    private static bool IsPathUnderFolder(string file, string folderName)
    {
        var directory = Path.GetDirectoryName(file);
        if (string.IsNullOrWhiteSpace(directory))
            return false;

        return directory
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => segment.Equals(folderName, StringComparison.OrdinalIgnoreCase));
    }

    private static void TryAddEligibleFile(List<FileInfoEx> eligibleFiles, string baseDirectory, string file)
    {
        try
        {
            var fileInfo = new FileInfo(file);
            var relativePath = (Path.GetDirectoryName(file) ?? string.Empty)
                .Replace(baseDirectory, "")
                .TrimStart(Path.DirectorySeparatorChar);
            var isImage = IsImageFile(file);
            var lineCount = isImage ? 0 : CountLines(file);

            eligibleFiles.Add(new FileInfoEx
            {
                FullName = file,
                RelativePath = relativePath,
                LineCount = lineCount,
                IsImage = isImage
            });
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"处理文件 {file} 时出错: {ex}");
        }
    }

    // 计算日志文件行数（图片文件不调用此方法）
    private static int CountLines(string filePath)
    {
        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            using var reader = new StreamReader(stream);
            int count = 0;

            // 限制最大计数，避免超大文件占用过多内存
            while (reader.ReadLine() != null && count <= MAX_LINES + 1)
                count++;

            return count;
        }
        catch (FileNotFoundException)
        {
            LoggerHelper.Warning($"文件不存在: {filePath}");
            return int.MaxValue;
        }
        catch (UnauthorizedAccessException)
        {
            LoggerHelper.Warning($"无权访问文件: {filePath}");
            return int.MaxValue;
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"读取文件失败: {filePath}", ex);
            return int.MaxValue;
        }
    }
}
