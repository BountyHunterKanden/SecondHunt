using MphRead;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Framing;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// A Prime suit's arm cannon drawn where its own game draws it (owner 2026-12-24: "all should look exactly as they do in
// each prime game"), for a gun whose import carries the game's rules (HdGun.PrimeRules, Core PrimeGunDriver.cs). An
// older import has none and keeps DrawPrimeGun's MPH placement.
//   placement   the game's: the gun at its tweak position in front of the camera, riding the arm-motion rig
//               (PrimeGunDriver.CameraMatrix), seen through the game's own field of view (55 top to bottom) instead of
//               MPH's gun lens. The picture is the game's at any distance from the eye, so the whole arrangement is
//               scaled about the eye until its muzzle is as far out as MPH's: walls then cover it as they do MPH's gun.
//   fit         CampaignGun.Fit, one uniform on-screen scale about the screen's bottom right corner (owner 2026-12-24: "if
//               its way bigger or smaller than the MPH arm cannon we need to scale properly without changing the models
//               themselves"). 1 = the game's own framing. The model, its clips and the placement are untouched by it.
//   effects     MPH's muzzle flash and charge glow are drawn at the Prime muzzle (PlayerEntity.HostFxMuzzle).
// Draw only: shots still leave MPH's muzzle point.
internal sealed partial class CampaignRenderer
{
    // the gun's model matrix and projection by its game's rules; false for a gun without them
    bool PrimeGunPlacement(Scene scene, out Matrix4 model, out Matrix4 proj)
    {
        model = proj = default;
        PrimeGunDriver? driver = _gun?.Viewmodel.Driver;
        if (driver == null || _host == null) return false;
        Matrix4 view = GunView(scene);
        model = driver.ModelMatrix(view, PrimeGunDepth(driver, view));
        proj = PrimeGunProjection(scene, driver);
        return true;
    }

    // the left arm's model matrix while a fidget shows it (the gun's projection); false when there is nothing to draw
    bool PrimeArmPlacement(Scene scene, out Matrix4 model)
    {
        model = default;
        PrimeGunDriver? driver = _gun?.Viewmodel.Driver;
        if (driver?.Arm?.Active != true || _host == null) return false;
        Matrix4 view = GunView(scene);
        model = driver.ArmMatrix(view, PrimeGunDepth(driver, view));
        return true;
    }

    // how far the arrangement is scaled about the eye: MPH's own muzzle depth over the Prime muzzle's
    float PrimeGunDepth(PrimeGunDriver driver, Matrix4 view)
    {
        PlayerEntity p = _host!.Player;
        Vector3 mph = Vector3.TransformPosition(new Vector3(0, 0, Fixed.ToFloat(p.Values.MuzzleOffset)), p.GunDrawTransform * view);
        float ahead = driver.RestMuzzleAhead(_gun!.RestMuzzle);
        float depth = -mph.Z;
        // a view that isn't the player's own eye (a turned replay view): MPH's usual muzzle depth
        if (!(depth > 0.1f && depth < 2f)) depth = 0.5f;
        return ahead > 1e-3f ? depth / ahead : 1;
    }

    // the game's field of view, narrowed with MPH's zoom the way MPH's own gun lens is, and the fit scale about the
    // bottom right corner. Only the x/y terms differ from the scene's projection, so depth against the room is unchanged
    Matrix4 PrimeGunProjection(Scene scene, PrimeGunDriver driver)
    {
        float camFov = _host!.Player.CameraInfo.Fov > 0 ? _host.Player.CameraInfo.Fov : ViewFraming.MphFovY;
        float zoom = MathF.Tan(camFov * MathF.PI / 360) / MathF.Tan(ViewFraming.MphFovY * MathF.PI / 360);
        float fov = 2 * MathF.Atan(MathF.Tan(driver.FovY * MathF.PI / 360) * zoom) * 180 / MathF.PI;
        Matrix4 proj = ViewFraming.VanillaProjection(scene.PerspectiveMatrix, fov, _width / (float)_height);
        float fit = _gun!.Fit;
        if (fit != 1)
        {
            Matrix4 corner = Matrix4.Identity;
            corner.M11 = fit; corner.M22 = fit;
            corner.M41 = 1 - fit; corner.M42 = -(1 - fit);
            proj *= corner;
        }
        return proj;
    }

    // Render, after UpdateArmCannon cleared the effect anchors: MPH's muzzle flash and charge glow on the Prime muzzle.
    // MPH draws them on its gun matrix through its own gun lens, so the anchor is the point there that shows where the
    // Prime muzzle shows through the Prime lens, at the muzzle's depth.
    void PrimeGunFx(Scene scene)
    {
        if (!_gunActive || _host == null || _gun?.Viewmodel.Driver is not PrimeGunDriver driver || _gun.Viewmodel.MuzzleBone < 0) return;
        PlayerEntity p = _host.Player;
        Matrix4 view = GunView(scene);
        Matrix4 model = driver.ModelMatrix(view, PrimeGunDepth(driver, view));
        Vector3 v = Vector3.TransformPosition(_gun.Viewmodel.BonePosition(_gun.Viewmodel.MuzzleBone), model * view);
        Matrix4 prime = PrimeGunProjection(scene, driver), mph = GunProjection(scene);
        Vector4 c = new Vector4(v, 1) * prime;
        if (c.W <= 1e-5f || MathF.Abs(mph.M11) < 1e-6f || MathF.Abs(mph.M22) < 1e-6f) return;
        // the same screen point at the same depth through MPH's gun lens (symmetric: x' = ndc.x * w / M11)
        v.X = c.X / c.W * -v.Z / mph.M11;
        v.Y = c.Y / c.W * -v.Z / mph.M22;
        Matrix4 gun = p.GunDrawTransform * view;
        p.HostFxMuzzle = Vector3.TransformPosition(v, gun.Inverted());
    }
}
