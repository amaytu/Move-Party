using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Imitacoes.Interaction
{
    /// <summary>
    /// Navegação dos menus pelo teclado, sobre os mesmos <see cref="GestureButton"/> dos gestos:
    /// <list type="bullet">
    /// <item><b>Setas</b>: move o foco para o botão mais próximo naquela direção.</item>
    /// <item><b>Tab / Shift+Tab</b>: próximo / anterior, em ordem de leitura.</item>
    /// <item><b>Enter / Espaço</b>: aciona o botão com foco (sem foco: foca o primeiro).</item>
    /// </list>
    /// Mexer o mouse tira o foco do teclado (um destaque de cada vez).
    /// </summary>
    [AddComponentMenu("Imitações/Menu Keyboard Navigator")]
    [DefaultExecutionOrder(-20)] // antes do GameManager: o Enter que acionou um botão não confirma a tela seguinte
    public sealed class MenuKeyboardNavigator : MonoBehaviour
    {
        /// <summary>Frame em que o Enter/Espaço foi usado por um botão (o GameManager não usa o mesmo aperto).</summary>
        public static int ConfirmConsumedFrame { get; private set; } = -1;

        /// <summary>Espaço também confirma (desligado com o sensor simulado, onde Espaço = mãos para cima).</summary>
        public bool SpaceConfirms { get; set; } = true;

        private readonly List<GestureButton> buttons = new List<GestureButton>();

        private void Update()
        {
            Keyboard kb = Keyboard.current;
            CollectButtons();
            if (buttons.Count == 0) return;

            Mouse mouse = Mouse.current;
            if (mouse != null && mouse.delta.ReadValue().sqrMagnitude > 4f && GestureButton.KeyboardFocus != null)
                GestureButton.SetKeyboardFocus(null);

            if (kb == null) return;

            GestureButton focus = GestureButton.KeyboardFocus;
            if (focus != null && !buttons.Contains(focus)) focus = null;

            Vector2 dir = Vector2.zero;
            if (kb.upArrowKey.wasPressedThisFrame) dir = Vector2.up;
            else if (kb.downArrowKey.wasPressedThisFrame) dir = Vector2.down;
            else if (kb.leftArrowKey.wasPressedThisFrame) dir = Vector2.left;
            else if (kb.rightArrowKey.wasPressedThisFrame) dir = Vector2.right;

            if (dir != Vector2.zero)
            {
                GestureButton.SetKeyboardFocus(focus == null ? buttons[0] : Nearest(focus, dir) ?? focus);
                return;
            }

            if (kb.tabKey.wasPressedThisFrame)
            {
                bool back = kb.shiftKey.isPressed;
                int i = focus == null ? (back ? 0 : -1) : buttons.IndexOf(focus);
                int next = (i + (back ? -1 : 1) + buttons.Count) % buttons.Count;
                GestureButton.SetKeyboardFocus(buttons[next]);
                return;
            }

            bool confirm = kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame
                           || (SpaceConfirms && kb.spaceKey.wasPressedThisFrame);
            if (!confirm) return;

            ConfirmConsumedFrame = Time.frameCount;
            if (focus == null) GestureButton.SetKeyboardFocus(buttons[0]);
            else focus.Select();
        }

        /// <summary>Botões visíveis em ordem de leitura (de cima para baixo, da esquerda para a direita).</summary>
        private void CollectButtons()
        {
            buttons.Clear();
            foreach (GestureButton b in GestureButton.Visible)
                if (b != null && b.isActiveAndEnabled) buttons.Add(b);

            buttons.Sort((a, b) =>
            {
                Vector2 pa = ScreenCenter(a), pb = ScreenCenter(b);
                if (Mathf.Abs(pa.y - pb.y) > 20f) return pb.y.CompareTo(pa.y);
                return pa.x.CompareTo(pb.x);
            });
        }

        /// <summary>O botão mais perto na direção pedida (ângulo pesa: prefere o que está "bem na frente").</summary>
        private GestureButton Nearest(GestureButton from, Vector2 dir)
        {
            Vector2 origin = ScreenCenter(from);
            GestureButton best = null;
            float bestScore = float.MaxValue;
            foreach (GestureButton b in buttons)
            {
                if (b == from) continue;
                Vector2 delta = ScreenCenter(b) - origin;
                float distance = delta.magnitude;
                if (distance < 1f) continue;
                float alignment = Vector2.Dot(delta / distance, dir);
                if (alignment < 0.3f) continue;
                float score = distance * (2f - alignment);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = b;
                }
            }
            return best;
        }

        private static Vector2 ScreenCenter(GestureButton b)
        {
            var rect = (RectTransform)b.transform;
            return RectTransformUtility.WorldToScreenPoint(null, rect.TransformPoint(rect.rect.center));
        }
    }
}
