using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Moq;
using Xunit;

namespace Packaging.Targets.Tests
{
    public class TaskLoggingTests
    {
        [Theory]
        [InlineData("deb", "DEB package")]
        [InlineData("rpm", "RPM package")]
        [InlineData("tarball", "tarball")]
        [InlineData("zip", "zip archive")]
        public void PackagingTasksLogStartAndCompletion(string format, string description)
        {
            string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
            string publishDir = Path.Combine(directory, "publish");
            string packagePath = Path.Combine(directory, "package." + format);
            Directory.CreateDirectory(publishDir);

            try
            {
                File.WriteAllText(Path.Combine(publishDir, "file.txt"), "test content");
                var messages = new List<BuildMessageEventArgs>();
                var engine = new Mock<IBuildEngine>();
                engine.Setup(e => e.LogMessageEvent(It.IsAny<BuildMessageEventArgs>()))
                    .Callback<BuildMessageEventArgs>(messages.Add);

                Task task;
                switch (format)
                {
                    case "deb":
                        task = new DebTask
                        {
                            PublishDir = publishDir, DebPath = packagePath,
                            DebTarPath = Path.Combine(directory, "data.tar"), DebTarXzPath = Path.Combine(directory, "data.tar.xz"),
                            Prefix = "/usr/share/test", Version = "1.0", PackageName = "test",
                            Maintainer = "Test <test@example.com>", Description = "Test package", Section = "misc", Priority = "optional",
                            Content = Array.Empty<ITaskItem>(),
                        };
                        break;
                    case "rpm":
                        task = new RpmTask
                        {
                            PublishDir = publishDir, RpmPath = packagePath, CpioPath = Path.Combine(directory, "data.cpio"),
                            Prefix = "/usr/share/test", Version = "1.0", Release = "1", PackageName = "test",
                            Vendor = "Test", Description = "Test package", Content = Array.Empty<ITaskItem>(),
                        };
                        break;
                    case "tarball":
                        task = new TarballTask
                        {
                            PublishDir = publishDir, TarballPath = packagePath, Prefix = ".", Content = Array.Empty<ITaskItem>(),
                        };
                        break;
                    case "zip":
                        task = new ZipTask { PublishDir = publishDir, ZipPath = packagePath };
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(format));
                }

                task.BuildEngine = engine.Object;
                Assert.True(task.Execute());
                Assert.True(File.Exists(packagePath));
                Assert.Collection(
                    messages,
                    message =>
                    {
                        Assert.Equal(MessageImportance.High, message.Importance);
                        Assert.Equal($"Creating {description} '{packagePath}' from folder '{publishDir}'", message.Message);
                    },
                    message =>
                    {
                        Assert.Equal(MessageImportance.High, message.Importance);
                        Assert.Equal($"Created {description} '{packagePath}' from folder '{publishDir}'", message.Message);
                    });
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public void FailedPackagingDoesNotLogCompletion()
        {
            var messages = new List<BuildMessageEventArgs>();
            var engine = new Mock<IBuildEngine>();
            engine.Setup(e => e.LogMessageEvent(It.IsAny<BuildMessageEventArgs>()))
                .Callback<BuildMessageEventArgs>(messages.Add);
            var task = new ZipTask
            {
                BuildEngine = engine.Object,
                PublishDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()),
                ZipPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "package.zip"),
            };

            Assert.Throws<DirectoryNotFoundException>(() => task.Execute());
            var message = Assert.Single(messages);
            Assert.Equal(MessageImportance.High, message.Importance);
            Assert.StartsWith("Creating zip archive ", message.Message);
        }
    }
}
