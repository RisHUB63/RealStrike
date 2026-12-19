using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace RWS.UI
{
    /// <summary>
    /// Letter spacing for UI text (Unity's own Text has none): every character is moved sideways by Spacing x its position, the way
    /// the Figma file's "tracking" works. Spacing is in canvas units (em fraction x font size). Single-line text.
    /// </summary>
    [RequireComponent(typeof(Text))]
    public class LetterSpacing : BaseMeshEffect
    {
        public float Spacing;
        static readonly List<UIVertex> Verts = new List<UIVertex>();

        public override void ModifyMesh(VertexHelper vh)
        {
            if (!IsActive() || Mathf.Abs(Spacing) < 0.001f || vh.currentVertCount == 0) return;
            Verts.Clear();
            vh.GetUIVertexStream(Verts);
            int quads = Verts.Count / 6;                // one character = two triangles = 6 vertices
            if (quads < 2) return;

            // keep left / centre / right aligned text where it was: spread the extra width around the anchor
            float total = (quads - 1) * Spacing;
            var text = (Text)graphic;
            float anchorShift = 0f;
            switch (text.alignment)
            {
                case TextAnchor.UpperCenter: case TextAnchor.MiddleCenter: case TextAnchor.LowerCenter: anchorShift = -total * 0.5f; break;
                case TextAnchor.UpperRight: case TextAnchor.MiddleRight: case TextAnchor.LowerRight: anchorShift = -total; break;
            }

            for (int i = 0; i < Verts.Count; i++)
            {
                var v = Verts[i];
                v.position.x += (i / 6) * Spacing + anchorShift;
                Verts[i] = v;
            }
            vh.Clear();
            vh.AddUIVertexTriangleStream(Verts);
        }
    }
}
