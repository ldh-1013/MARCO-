using UnityEngine;

namespace Marco.Network.Round
{
    // 부록 A [태그 판정] 각도 판정(기획서 §3.1-2): 술래 몸 정면과 대상 방향을 모두 수평면에 투영한 각도가 ±halfAngle 이내.
    // [12-09 V39-C] 서버 재검증에만 지연 여유(slack, 수평 거리 m)를 준다 — 거리 여유와 같은 값(NetworkRound.tagServerTolerance, 새 수치 없음).
    // 대상의 수평 위치를 중심으로 반경 slack인 원판 위에서 정면에 가장 가까운 점이 ±halfAngle 안이면 통과한다. 원판이 술래 뒤로 걸치는
    // 경우를 막기 위해 대상 방향이 정면 쪽 반구(내적 ≥ 0)에 있어야 한다. slack = 0(클라 판정)은 예전 계산 그대로다.
    // NetworkRound.TryFindTagTarget(클라 · 서버 공용)이 이 함수 하나를 부른다.
    public static class TagConeRules
    {
        public static bool WithinCone(Vector3 forward, Vector3 offset, float halfAngle, float slack)
        {
            Vector3 fw = Vector3.ProjectOnPlane(forward, Vector3.up);
            Vector3 flat = Vector3.ProjectOnPlane(offset, Vector3.up);
            if (slack <= 0f) return Vector3.Angle(fw, flat) <= halfAngle;
            if (Vector3.Dot(fw, flat) < 0f) return false;
            float distance = flat.magnitude;
            if (distance <= slack) return true;
            return Vector3.Angle(fw, flat) - Mathf.Asin(slack / distance) * Mathf.Rad2Deg <= halfAngle;
        }

        // The widest horizontal angle WithinCone accepts at this horizontal distance (for the report table and tests).
        public static float MaxAngle(float flatDistance, float halfAngle, float slack)
        {
            if (slack <= 0f) return halfAngle;
            if (flatDistance <= slack) return 90f;
            return Mathf.Min(90f, halfAngle + Mathf.Asin(slack / flatDistance) * Mathf.Rad2Deg);
        }
    }
}
