using UnityEngine;

namespace Marco.Network.Player
{
    // [12-02 플레이테스트 E] 이동 입력은 키보드(W A S D · 방향키)만 읽는다.
    // Unity 기본 Input Manager의 "Horizontal"/"Vertical" 축은 키보드 말고 모든 조이스틱(joyNum 0 = 연결된 아무 장치)의 축 0/1도 함께 읽는다
    // (데드존 0.19). 패드 · 조이스틱 · 레이싱 휠 · 일부 HID 장치가 드리프트하면 W만 눌러도 옆으로 밀려 대각선으로 간다 — 한 사람만 겪은 증상과 맞는다.
    // 이 게임은 패드를 지원하지 않으므로(기획서 12.6 입력 = 키보드 · 마우스) 키 입력만 쓴다. 조이스틱을 쓰려면 AllowJoystickAxes를 켠다.
    public static class MoveInput
    {
        public static bool AllowJoystickAxes = false;

        public static float Horizontal =>
            AllowJoystickAxes ? Input.GetAxisRaw("Horizontal") : Axis(KeyCode.D, KeyCode.RightArrow, KeyCode.A, KeyCode.LeftArrow);

        public static float Vertical =>
            AllowJoystickAxes ? Input.GetAxisRaw("Vertical") : Axis(KeyCode.W, KeyCode.UpArrow, KeyCode.S, KeyCode.DownArrow);

        // +1 / −1 / 0 (both pressed cancel), like GetAxisRaw for keys.
        public static float Axis(KeyCode positive, KeyCode altPositive, KeyCode negative, KeyCode altNegative) =>
            (Input.GetKey(positive) || Input.GetKey(altPositive) ? 1f : 0f) - (Input.GetKey(negative) || Input.GetKey(altNegative) ? 1f : 0f);

        // The move direction on the horizontal plane: the body's yaw only (never pitch or roll), unit length at most.
        public static Vector3 Planar(Transform body, float vertical, float horizontal)
        {
            Vector3 forward = Vector3.ProjectOnPlane(body.forward, Vector3.up);
            Vector3 right = Vector3.ProjectOnPlane(body.right, Vector3.up);
            forward = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
            right = right.sqrMagnitude > 1e-6f ? right.normalized : Vector3.right;
            return Vector3.ClampMagnitude(forward * vertical + right * horizontal, 1f);
        }
    }
}
