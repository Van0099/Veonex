using System.Text.RegularExpressions;
using Veonex.Mathematics;
using Veonex.UI;

namespace Veonex.Game;

/// <summary>
/// In-game performance HUD.
/// </summary>
public sealed class Hud
{
	private static readonly Regex DrawCallsPattern = new(
		@"(?:Draw\s*Calls?|Draws)\s*[:=]?\s*(\d+)",
		RegexOptions.Compiled | RegexOptions.IgnoreCase);

	private static readonly Regex InstancesPattern = new(
		@"(?:Instances?|Instance\s*Count)\s*[:=]?\s*(\d+)",
		RegexOptions.Compiled | RegexOptions.IgnoreCase);

	private readonly Element _fpsLabel;
	private readonly Element _drawCallsLabel;
	private readonly Element _instancesLabel;

	public UIDocument Document { get; }

	public Hud(string fontPath)
	{
		Document = new UIDocument
		{
			Name = "HUD"
		};

		_fpsLabel = TextPrefab.Create(
			name: "FPS",
			content: "0 FPS",
			fontPath: fontPath,
			fontSize: 12.0,
			position: new DVector2(6.0, 6.0),
			size: new DVector2(180.0, 24.0));

		_drawCallsLabel = TextPrefab.Create(
			name: "DrawCalls",
			content: "Draw Calls: --",
			fontPath: fontPath,
			fontSize: 12.0,
			position: new DVector2(6.0, 30.0),
			size: new DVector2(140.0, 24.0));

		_instancesLabel = TextPrefab.Create(
			name: "Instances",
			content: "Instances: --",
			fontPath: fontPath,
			fontSize: 12.0,
			position: new DVector2(150.0, 30.0),
			size: new DVector2(180.0, 24.0));

		Document.Root.AddChild(_fpsLabel);
		Document.Root.AddChild(_drawCallsLabel);
		Document.Root.AddChild(_instancesLabel);
	}

	public void SetFPS(int fps)
	{
		_fpsLabel.Get<Text>().Content = $"{fps} FPS";
	}

	public void SetDrawCalls(string diagnostics)
	{
		Match match = DrawCallsPattern.Match(diagnostics);

		if (!match.Success)
			return;

		_drawCallsLabel.Get<Text>().Content =
			$"Draw Calls: {match.Groups[1].Value}";
	}

	public void SetInstances(string diagnostics)
	{
		Match match = InstancesPattern.Match(diagnostics);

		if (!match.Success)
			return;

		_instancesLabel.Get<Text>().Content =
			$"Instances: {match.Groups[1].Value}";
	}

	public void Update(double deltaTime)
	{
		Document.Update(deltaTime);
	}
}