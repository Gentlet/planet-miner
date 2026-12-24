using UnityEngine;

/// <summary>각 View 인스턴스의 비배율 0.2초 갱신 주기. 활성화/명시적 갱신은 기존 파생형이 소유한다.</summary>
public abstract class PeriodicWorldView : MonoBehaviour
{
    private float _nextRefresh;
    private Unity.Entities.World _lastWorld;

    protected void LateUpdate()
    {
        // 기존 World가 소유한 표시 리소스는 이미 해제될 수 있다. 전환 프레임에는 주기를 기다리지 않는다.
        var current = Unity.Entities.World.DefaultGameObjectInjectionWorld;
        if (ReferenceEquals(current, _lastWorld) && Time.unscaledTime < _nextRefresh)
        {
            return;
        }

        _lastWorld = current;
        _nextRefresh = Time.unscaledTime + 0.2f;
        Refresh();
    }

    public abstract void Refresh();
}
