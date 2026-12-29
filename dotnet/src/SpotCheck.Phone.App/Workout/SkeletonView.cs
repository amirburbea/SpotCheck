using SpotCheck.Protocol;

namespace SpotCheck.Phone.App.Workout;

/// <summary>Draws the lifter as lines on black, mirrored like a gym mirror. The camera's picture itself is never shown.</summary>
public sealed class SkeletonView : GraphicsView, IDrawable
{
    private const float MinVisibility = 0.55f, Inset = 12, LineWidth = 4, RedLineWidth = 6, JointRadius = 4, HeadRadius = 8;
    private const int Nose = 0, LeftShoulder = 11, RightShoulder = 12;
    private static readonly Color BoneColor = Color.FromArgb("#60A5FA"), JointColor = Color.FromArgb("#93C5FD"), RedBone = Color.FromArgb("#E06C65"), RedJoint = Color.FromArgb("#E05252");
    private static readonly Color GoodGuide = Color.FromArgb("#9960A5FA"), WaitingGuide = Color.FromArgb("#99F2C14E");
    private static readonly int[] Joints = [Nose, LeftShoulder, RightShoulder, 13, 14, 15, 16, 23, 24, 25, 26, 27, 28];

    // Shoulders, arms, sides, hips and legs.
    private static readonly (int From, int To)[] Bones = [(11, 12), (11, 13), (13, 15), (12, 14), (14, 16), (11, 23), (12, 24), (23, 24), (23, 25), (25, 27), (24, 26), (26, 28)];

    public static readonly BindableProperty LifterProperty = BindableProperty.Create(nameof(Lifter), typeof(PoseFrame), typeof(SkeletonView), propertyChanged: OnLifterChanged);
    public static readonly BindableProperty RedJointsProperty = BindableProperty.Create(nameof(RedJoints), typeof(IReadOnlyList<int>), typeof(SkeletonView), propertyChanged: Redraw);
    public static readonly BindableProperty HasGuideProperty = BindableProperty.Create(nameof(HasGuide), typeof(bool), typeof(SkeletonView), true, propertyChanged: Redraw);
    public static readonly BindableProperty IsLinedUpProperty = BindableProperty.Create(nameof(IsLinedUp), typeof(bool), typeof(SkeletonView), false, propertyChanged: Redraw);

    /// <summary>Kept when the lifter leaves, so the guide doesn't jump.</summary>
    private float _aspectRatio = 0.75f;

    public SkeletonView() => this.Drawable = this;

    public PoseFrame? Lifter
    {
        get => (PoseFrame?)this.GetValue(LifterProperty);
        set => this.SetValue(LifterProperty, value);
    }

    public IReadOnlyList<int>? RedJoints
    {
        get => (IReadOnlyList<int>?)this.GetValue(RedJointsProperty);
        set => this.SetValue(RedJointsProperty, value);
    }

    /// <summary>A dashed line around what the camera sees.</summary>
    public bool HasGuide
    {
        get => (bool)this.GetValue(HasGuideProperty);
        set => this.SetValue(HasGuideProperty, value);
    }

    public bool IsLinedUp
    {
        get => (bool)this.GetValue(IsLinedUpProperty);
        set => this.SetValue(IsLinedUpProperty, value);
    }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        RectF view = this.Fit(dirtyRect);
        if (this.HasGuide)
        {
            canvas.StrokeSize = 2;
            canvas.StrokeColor = this.IsLinedUp ? GoodGuide : WaitingGuide;
            canvas.StrokeDashPattern = [4, 3];
            canvas.DrawRectangle(view);
            canvas.StrokeDashPattern = null;
        }
        if (this.Lifter is not { } lifter)
        {
            return;
        }
        ImageLandmark[] joints = lifter.ImageLandmarks;
        IReadOnlyList<int> red = this.RedJoints ?? [];
        canvas.StrokeLineCap = LineCap.Round;
        if (IsVisible(Nose) && IsVisible(LeftShoulder) && IsVisible(RightShoulder))
        {
            PointF left = PointOf(LeftShoulder), right = PointOf(RightShoulder);
            DrawBone(PointOf(Nose), new((left.X + right.X) / 2, (left.Y + right.Y) / 2), false);
        }
        foreach ((int from, int to) in Bones)
        {
            if (IsVisible(from) && IsVisible(to))
            {
                DrawBone(PointOf(from), PointOf(to), red.Contains(from) || red.Contains(to));
            }
        }
        foreach (int joint in Joints.Where(IsVisible))
        {
            canvas.FillColor = red.Contains(joint) ? RedJoint : JointColor;
            canvas.FillCircle(PointOf(joint), joint == Nose ? HeadRadius : JointRadius);
        }

        bool IsVisible(int joint) => joints[joint].Visibility >= MinVisibility;

        PointF PointOf(int joint) => new(view.Right - (joints[joint].X * view.Width), view.Top + (joints[joint].Y * view.Height));

        void DrawBone(PointF from, PointF to, bool isRed)
        {
            canvas.StrokeColor = isRed ? RedBone : BoneColor;
            canvas.StrokeSize = isRed ? RedLineWidth : LineWidth;
            canvas.DrawLine(from, to);
        }
    }

    private static void OnLifterChanged(BindableObject view, object? before, object? after)
    {
        if (after is PoseFrame { AspectRatio: > 0 } lifter)
        {
            ((SkeletonView)view)._aspectRatio = lifter.AspectRatio;
        }
        Redraw(view, before, after);
    }

    private static void Redraw(BindableObject view, object? before, object? after) => ((SkeletonView)view).Invalidate();

    /// <summary>The camera's shape, as large as fits, so the lifter isn't stretched.</summary>
    private RectF Fit(RectF space)
    {
        float width = Math.Max(0, space.Width - (2 * Inset)), height = Math.Max(0, space.Height - (2 * Inset));
        SizeF size = width > height * this._aspectRatio ? new(height * this._aspectRatio, height) : new(width, width / this._aspectRatio);
        return new(space.Center.X - (size.Width / 2), space.Center.Y - (size.Height / 2), size.Width, size.Height);
    }
}
