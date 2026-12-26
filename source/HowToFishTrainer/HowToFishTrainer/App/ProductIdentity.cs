using System;
using System.IO;

namespace HowToFishTrainer.App;

public static class ProductIdentity
{
	public const string ProductName = "AbyssalCrab Studio";

	public const string GameName = "How to Fish";

	public const string AppVersion = "1.1.37";

	internal static bool IsPreview { get; } = Array.Exists(Environment.GetCommandLineArgs(),
		arg => arg.Equals("--ui-preview", StringComparison.OrdinalIgnoreCase));

	public static string AppDataDirectory { get; } = IsPreview
		? Path.Combine(Path.GetTempPath(), $"AbyssalCrabStudio-preview-{Guid.NewGuid():N}")
		: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AbyssalCrab Studio", "HowToFishTrainer");
}
