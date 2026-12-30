using UnityEngine;

/// <summary>건설 도구가 소비하지 않은 마지막 독립 누름만 정보 선택에 전달한다.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(WorldInputController), typeof(WorldConstructionController), typeof(WorldSelectionController))]
public sealed class WorldInteractionController : MonoBehaviour
{
    private WorldInputController _input;
    private WorldConstructionController _tools;
    private WorldSelectionController _selection;
    private bool _waitForRelease;
    private void OnEnable()
    {
        _input = GetComponent<WorldInputController>();
        _tools = GetComponent<WorldConstructionController>();
        _selection = GetComponent<WorldSelectionController>();
        _tools.RouteExternally();
        _waitForRelease = _input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Held);
        _input.FrameReady += OnFrame;
    }

    private void OnDisable()
    {
        if (_input != null)
        {
            _input.FrameReady -= OnFrame;
        }

        if (_tools != null)
        {
            _tools.CancelGesture();
        }

        _waitForRelease = true;
    }

    private void OnFrame(WorldInputFrame frame)
    {
        if (!isActiveAndEnabled)
        {
            return;
        }

        if (_waitForRelease)
        {
            if (frame.Primary.HasFlag(WorldPointerButtonStateEnum.Released) ||
                frame.Primary.HasFlag(WorldPointerButtonStateEnum.Cancelled))
            {
                _waitForRelease = false;
            }
            else
            {
                frame = new WorldInputFrame(frame.FrameNumber, frame.HasWorldPosition, frame.ScreenPosition,
                    frame.WorldPosition, frame.GridCell, WorldPointerButtonStateEnum.None, frame.Secondary,
                    frame.Construction, frame.PointerSteps);
            }
        }

        if (_tools.HandleFrame(frame) is WorldPointerStep press)
        {
            _selection.SelectAt(press.WorldPosition, press.GridCell);
        }

        if (frame.Construction.Has(WorldConstructionCommandEnum.Cancel))
        {
            _selection.RequestClear();
        }
    }
}
