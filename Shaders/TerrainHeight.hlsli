// The game does not draw far ground where it is. From thirty kilometres off it is drawn flatter and flatter, until from seventy on it has
// a fifth of its height left over the planet's average radius (Geometry/VertexTemplateBase.hlsli): so that has to be taken back here, or a far
// mountain would be as bare as the plain under it, and its snow line would slide up and down it as the camera came nearer. How much is
// taken off goes by how far off the ground is before that is done to it, which is not known here. Where it can have been, its true
// height is between the drawn one and five times that (over the average radius), and it is found by halving that span fourteen times:
// a fifteen-thousandth of it. (Worked out from the drawn distance once and again, as it was first done, it was out by a kilometre
// and more on a mountain 30 to 70 km off, where how far off it is counts for most.) Near ground is drawn where it is.
float WS_Relief(float3 camRel, float3 from, float radius)
{
    float out0 = length(from), over = out0 - radius, high = over, reach = length(camRel);
    // No point in the search can move more than 4 * abs(over). Beyond the 70 km plateau
    // (plus a metre for roundoff), every step raises low. Keep the exact 14-step midpoint.
    [branch]
    if (reach - 4.0 * abs(over) > 70001.0)
        high = over * (5.0 - 2.0 / 16384.0);
    else if (reach + 4.0 * abs(over) > 30000.0)
    {
        // (So far up or down from where it is drawn that it is 4 t times as high as drawn; at t = 0 the game has taken off too little to
        // have drawn it there, and at t = 1 too much.)
        float along = dot(camRel, from) / max(out0, 1.0), low = 0.0, up = 1.0;
        [loop]
        for (int i = 0; i < 14; i++)
        {
            float t = 0.5 * (low + up), moved = 4.0 * over * t;
            float far = sqrt(max(reach * reach + 2.0 * moved * along + moved * moved, 0.0));
            if ((1.0 + 4.0 * t) * (1.0 - clamp((far - 30000.0) / 50000.0, 0.0, 0.8)) < 1.0)
                low = t;
            else
                up = t;
        }

        high = over * (1.0 + 2.0 * (low + up));
    }

    return high;
}
