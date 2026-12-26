using System.Numerics;
using Robust.Shared.GameStates;
using Robust.Shared.Maths;
using Robust.Shared.Serialization.Manager.Attributes;
using Robust.Shared.ViewVariables;

namespace Robust.Shared.GameObjects;

/// <summary>
/// Map-level directional daylight. Content can drive colour, energy and travel direction
/// from the day cycle. The client draws it into the existing light map.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DirectionalLightComponent : Component
{
    [ViewVariables(VVAccess.ReadWrite)]
    [DataField, AutoNetworkedField]
    public bool Enabled = true;

    /// <summary>
    /// Direction the light travels, in world space. Shadows fall along this vector.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    [DataField, AutoNetworkedField]
    public Vector2 Direction { get; set; } = Vector2.UnitX;

    [ViewVariables(VVAccess.ReadWrite)]
    [DataField, AutoNetworkedField]
    public Color Color { get; set; } = Color.FromHex("#FFF4D6");

    [ViewVariables(VVAccess.ReadWrite)]
    [DataField, AutoNetworkedField]
    public float Energy { get; set; }

    /// <summary>
    /// Length of the visual wall shadow, in metres.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    [DataField, AutoNetworkedField]
    public float ShadowLength { get; set; } = 1.4f;
}
