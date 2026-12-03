using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Packaging.Targets.IO;

namespace Packaging.Targets.Deb
{
    internal class DebPackageCreator
    {
        private const LinuxFileMode ArFileMode = LinuxFileMode.S_IRUSR | LinuxFileMode.S_IWUSR | LinuxFileMode.S_IRGRP |
                                                 LinuxFileMode.S_IROTH | LinuxFileMode.S_IFREG;

        public static DebPackage BuildDebPackage(
            List<ArchiveEntry> archiveEntries,
            string name,
            string description,
            string maintainer,
            string version,
            string arch,
            bool createUser,
            string userName,
            bool installService,
            string serviceName,
            string prefix,
            string section,
            string priority,
            string homepage,
            string preInstallScript,
            string postInstallScript,
            string preRemoveScript,
            string postRemoveScript,
            IEnumerable<string> additionalDependencies,
            IEnumerable<string> recommends,
            Action<DebPackage> additionalMetadata)
        {
            var pkg = new DebPackage
            {
                Md5Sums = archiveEntries.Where(e => e.Md5Hash != null)
                    .ToDictionary(
                        e => e.TargetPath.TrimStart('.', '/'),
                        e => BitConverter.ToString(e.Md5Hash).ToLower().Replace("-", string.Empty)),
                PackageFormatVersion = new Version(2, 0),
                ControlFile = new Dictionary<string, string>
                {
                    ["Package"] = name,
                    ["Version"] = version,
                    ["Architecture"] = arch,
                    ["Maintainer"] = maintainer,
                    ["Description"] = description,
                    ["Installed-Size"] = (archiveEntries.Sum(e => e.FileSize) / 1024).ToString()
                }
            };

            if (!string.IsNullOrEmpty(section))
            {
                pkg.ControlFile["Section"] = section;
            }

            if (!string.IsNullOrEmpty(priority))
            {
                pkg.ControlFile["Priority"] = priority;
            }

            if (!string.IsNullOrEmpty(homepage))
            {
                pkg.ControlFile["Homepage"] = homepage;
            }

            if (createUser)
            {
                // Add the user and group, under which the service runs.
                // These users are never removed because UIDs are re-used on Linux.
                pkg.PreInstallScript += $"/usr/sbin/groupadd -r {userName} 2>/dev/null || :\n" +
                                        $"/usr/sbin/useradd -g {userName} -s /sbin/nologin -r {userName} 2>/dev/null || :\n";
            }

            if (installService)
            {
                // Install and activate the service.
                pkg.PostInstallScript += $"systemctl daemon-reload\n";
                pkg.PostInstallScript += $"systemctl enable --now {serviceName}.service\n";
                pkg.PreRemoveScript += $"systemctl --no-reload disable --now {serviceName}.service\n";
            }

            // Remove all directories marked as such (these are usually directories which contain temporary files)
            foreach (var entryToRemove in archiveEntries.Where(e => e.RemoveOnUninstall))
            {
                pkg.PostRemoveScript += $"/bin/rm -rf {entryToRemove.TargetPath}\n";
            }

            if (!string.IsNullOrEmpty(preInstallScript))
            {
                pkg.PreInstallScript += preInstallScript.Trim().Replace("\r\n", "\n");

                if (!preInstallScript.EndsWith("\n"))
                {
                    pkg.PreInstallScript += "\n";
                }
            }

            if (!string.IsNullOrEmpty(postInstallScript))
            {
                pkg.PostInstallScript += postInstallScript.Trim().Replace("\r\n", "\n");

                if (!postInstallScript.EndsWith("\n"))
                {
                    pkg.PostInstallScript += "\n";
                }
            }

            if (!string.IsNullOrEmpty(preRemoveScript))
            {
                pkg.PreRemoveScript += preRemoveScript.Trim().Replace("\r\n", "\n");

                if (!preRemoveScript.EndsWith("\n"))
                {
                    pkg.PreRemoveScript += "\n";
                }
            }

            if (!string.IsNullOrEmpty(postRemoveScript))
            {
                pkg.PostRemoveScript += postRemoveScript.Trim().Replace("\r\n", "\n");

                if (!postRemoveScript.EndsWith("\n"))
                {
                    pkg.PostRemoveScript += "\n";
                }
            }

            if (additionalDependencies != null && additionalDependencies.Any())
            {
                pkg.ControlFile["Depends"] = string.Join(", ", additionalDependencies);
            }

            if (recommends != null && recommends.Any())
            {
                pkg.ControlFile["Recommends"] = string.Join(", ", recommends);
            }

            additionalMetadata?.Invoke(pkg);

            return pkg;
        }

        public static void WriteDebPackage(
            List<ArchiveEntry> archiveEntries,
            Stream tarXzStream,
            Stream targetStream,
            DebPackage pkg)
        {
            ArFileCreator.WriteMagic(targetStream);
            ArFileCreator.WriteEntry(targetStream, "debian-binary", ArFileMode, pkg.PackageFormatVersion + "\n");
            WriteControl(targetStream, pkg, archiveEntries);
            ArFileCreator.WriteEntry(targetStream, "data.tar.xz", ArFileMode, tarXzStream);
        }

        private static void WriteControl(Stream targetStream, DebPackage pkg, List<ArchiveEntry> entries)
        {
            var controlTar = new MemoryStream();
            using (var writer = TarFileCreator.CreateWriter(controlTar))
            {
                WriteControlEntry(writer, "./");
                WriteControlEntry(
                    writer,
                    "./control",
                    string.Join("\n", pkg.ControlFile
                        .OrderByDescending(x => x.Key == "Package").ThenBy(x => x.Key)
                        .Select(x => $"{x.Key}: {x.Value}")) + "\n");

                WriteControlEntry(
                    writer,
                    "./md5sums",
                    string.Join("\n", pkg.Md5Sums.Select(x => $"{x.Value}  {x.Key}")) + "\n");

                var execMode = LinuxFileMode.S_IRUSR | LinuxFileMode.S_IWUSR | LinuxFileMode.S_IXUSR |
                               LinuxFileMode.S_IRGRP | LinuxFileMode.S_IROTH;

                if (!string.IsNullOrWhiteSpace(pkg.PreInstallScript))
                {
                    WriteControlEntry(writer, "./preinst", $"#!/bin/sh\n{pkg.PreInstallScript}\n", execMode);
                }

                if (!string.IsNullOrWhiteSpace(pkg.PostInstallScript))
                {
                    WriteControlEntry(writer, "./postinst", $"#!/bin/sh\n{pkg.PostInstallScript}\n", execMode);
                }

                if (!string.IsNullOrWhiteSpace(pkg.PreRemoveScript))
                {
                    WriteControlEntry(writer, "./prerm", $"#!/bin/sh\n{pkg.PreRemoveScript}\n", execMode);
                }

                if (!string.IsNullOrWhiteSpace(pkg.PostRemoveScript))
                {
                    WriteControlEntry(writer, "./postrm", $"#!/bin/sh\n{pkg.PostRemoveScript}\n", execMode);
                }

                var confFiles = entries
                    .Where(e => e.Mode.HasFlag(LinuxFileMode.S_IFREG) && e.TargetPath.StartsWith("/etc/"))
                    .Select(e => e.TargetPath).ToList();
                if (confFiles.Any())
                {
                    WriteControlEntry(writer, "./conffiles", string.Join("\n", confFiles) + "\n");
                }
            }

            controlTar.Seek(0, SeekOrigin.Begin);

            var controlTarGz = new MemoryStream();
            using (var gzStream = new GZipStream(controlTarGz, CompressionMode.Compress, true))
            {
                controlTar.CopyTo(gzStream);
            }

            controlTarGz.Seek(0, SeekOrigin.Begin);
            ArFileCreator.WriteEntry(targetStream, "control.tar.gz", ArFileMode, controlTarGz);
        }

        private static void WriteControlEntry(TarWriter writer, string name, string data = null, LinuxFileMode? fileMode = null)
        {
            var mode = fileMode ?? LinuxFileMode.S_IRUSR | LinuxFileMode.S_IWUSR |
                       LinuxFileMode.S_IRGRP | LinuxFileMode.S_IROTH;
            mode |= data == null
                ? LinuxFileMode.S_IFDIR | LinuxFileMode.S_IXUSR | LinuxFileMode.S_IXGRP | LinuxFileMode.S_IXOTH
                : LinuxFileMode.S_IFREG;

            var entry = new ArchiveEntry
            {
                Mode = mode,
                TargetPath = name,
                Owner = "root",
                Group = "root",
                Modified = DateTimeOffset.UtcNow,
            };

            using (var s = new MemoryStream(data != null ? Encoding.UTF8.GetBytes(data) : Array.Empty<byte>()))
            {
                TarFileCreator.WriteEntry(writer, entry, s);
            }
        }
    }
}
