using System;
using Unity.Mathematics;
using UnityEngine;

[Flags]
public enum WorldPointerButtonStateEnum
{
    None = 0,
    Pressed = 1,
    Held = 2,
    Released = 4,
    Cancelled = 8
}

/// <summary>같은 갱신 안에서 바뀐 버튼의 좌표와 누름 당시 설정 키를 보존한다.</summary>
internal readonly struct WorldPointerStep
{
    public readonly Vector3 WorldPosition;
    public readonly int2 GridCell;
    public readonly WorldPointerButtonStateEnum Primary;
    public readonly WorldPointerButtonStateEnum Secondary;
    public readonly bool SettingsModifier;

    public WorldPointerStep(Vector3 worldPosition, int2 gridCell, WorldPointerButtonStateEnum primary,
        WorldPointerButtonStateEnum secondary, bool settingsModifier)
    {
        WorldPosition = worldPosition;
        GridCell = gridCell;
        Primary = primary;
        Secondary = secondary;
        SettingsModifier = settingsModifier;
    }
}

/// <summary>입력 컨트롤러가 카메라 반영 후 한 번 전달한다. 좌표가 없을 때도 Cancelled는 소비해야 한다.</summary>
public readonly struct WorldInputFrame
{
    public readonly int FrameNumber;
    public readonly bool HasWorldPosition;
    public readonly Vector2 ScreenPosition;
    public readonly Vector3 WorldPosition;
    public readonly int2 GridCell;
    public readonly WorldPointerButtonStateEnum Primary;
    public readonly WorldPointerButtonStateEnum Secondary;
    public readonly WorldConstructionInput Construction;
    internal readonly WorldPointerStep[] PointerSteps;

    public WorldInputFrame(int frameNumber, bool hasWorldPosition, Vector2 screenPosition,
        Vector3 worldPosition, int2 gridCell, WorldPointerButtonStateEnum primary, WorldPointerButtonStateEnum secondary,
        WorldConstructionInput construction = default)
        : this(frameNumber, hasWorldPosition, screenPosition, worldPosition, gridCell, primary, secondary, construction, null)
    {
    }

    internal WorldInputFrame(int frameNumber, bool hasWorldPosition, Vector2 screenPosition,
        Vector3 worldPosition, int2 gridCell, WorldPointerButtonStateEnum primary, WorldPointerButtonStateEnum secondary,
        WorldConstructionInput construction, WorldPointerStep[] pointerSteps)
    {
        FrameNumber = frameNumber;
        HasWorldPosition = hasWorldPosition;
        ScreenPosition = screenPosition;
        WorldPosition = worldPosition;
        GridCell = gridCell;
        Primary = primary;
        Secondary = secondary;
        Construction = construction;
        PointerSteps = pointerSteps;
    }

    internal bool HasPrimaryPress => (HasWorldPosition || PointerSteps != null) &&
        Primary.HasFlag(WorldPointerButtonStateEnum.Pressed);

    internal bool PointerCancelled => Primary.HasFlag(WorldPointerButtonStateEnum.Cancelled) ||
        Secondary.HasFlag(WorldPointerButtonStateEnum.Cancelled);

    internal WorldPointerStep CurrentPointer => new(WorldPosition, GridCell, Primary, Secondary, Construction.SettingsModifier);

    internal WorldPointerStep PrimaryPress
    {
        get
        {
            if (PointerSteps != null)
            {
                for (int i = PointerSteps.Length - 1; i >= 0; i--)
                {
                    if (PointerSteps[i].Primary.HasFlag(WorldPointerButtonStateEnum.Pressed))
                    {
                        return PointerSteps[i];
                    }
                }
            }
            return CurrentPointer;
        }
    }

    // 전이 배열이 없으면 현재 포인터가 0번이다. 양 버튼을 함께 누른 동작은 독립 선택으로 보내지 않는다.
    internal int LastSelectionPressIndex()
    {
        if (!HasPrimaryPress || PointerCancelled || Construction.Has(WorldConstructionCommandEnum.Cancel))
        {
            return -1;
        }
        if (PointerSteps == null)
        {
            return !Construction.SettingsModifier && Secondary == WorldPointerButtonStateEnum.None ? 0 : -1;
        }

        // 전이에는 바뀐 버튼만 들어 있다. 좌버튼 해제부터 누름까지 우버튼이 한 번이라도 겹쳤는지 확인한다.
        bool rightHeldAfterStep = Secondary.HasFlag(WorldPointerButtonStateEnum.Held);
        bool overlapsRight = rightHeldAfterStep;
        for (int i = PointerSteps.Length - 1; i >= 0; i--)
        {
            var step = PointerSteps[i];
            if (step.Primary.HasFlag(WorldPointerButtonStateEnum.Released))
            {
                // 더 이른 좌클릭 구간에 들어가므로 이후 구간의 겹침을 버린다.
                overlapsRight = rightHeldAfterStep;
            }
            if (step.Secondary != WorldPointerButtonStateEnum.None)
            {
                // 같은 전이의 우버튼 변경도 겹침이다. 해제 직전에는 눌려 있었고 누름 직전에는 풀려 있었다.
                overlapsRight = true;
                rightHeldAfterStep = step.Secondary.HasFlag(WorldPointerButtonStateEnum.Released);
            }
            if (step.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed) && !step.SettingsModifier && !overlapsRight)
            {
                return i;
            }
        }
        return -1;
    }
}

/// <summary>월드에서 접수한 누름만 유지한다. UI 진입으로 취소한 누름은 새 Press 전까지 재개하지 않는다.</summary>
public struct WorldPointerGesture
{
    private bool _accepted;

    public WorldPointerButtonStateEnum Advance(bool allowed, bool pressed, bool held, bool released)
    {
        if (!allowed)
        {
            return Cancel();
        }

        WorldPointerButtonStateEnum result = WorldPointerButtonStateEnum.None;
        if (pressed)
        {
            _accepted = true;
            result |= WorldPointerButtonStateEnum.Pressed;
        }

        if (!_accepted)
        {
            return result;
        }

        if (released)
        {
            result |= WorldPointerButtonStateEnum.Released;
            // 같은 입력 갱신의 해제 후 재누름은 최종 Held 상태의 새 제스처를 유지한다.
            if (!held)
            {
                _accepted = false;
                return result;
            }
        }

        if (held)
        {
            return result | WorldPointerButtonStateEnum.Held;
        }

        return result | Cancel();
    }

    public WorldPointerButtonStateEnum Cancel()
    {
        if (!_accepted)
        {
            return WorldPointerButtonStateEnum.None;
        }

        _accepted = false;
        return WorldPointerButtonStateEnum.Cancelled;
    }
}
