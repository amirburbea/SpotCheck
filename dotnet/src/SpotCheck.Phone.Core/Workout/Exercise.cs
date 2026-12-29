namespace SpotCheck.Phone.Core.Workout;

public enum WeightUnit
{
    Lb,
    Kg,
}

/// <summary>One exercise of the plan. The weight is always kept in kilograms, whatever it is shown in.</summary>
public sealed record Exercise(string Id, string Name, string Equipment, int Sets, int Reps, double WeightKg, int RestSeconds, string CameraHint, IReadOnlyList<string> Cues, bool IsNew = false, WeightUnit Unit = WeightUnit.Lb)
{
    private const double LbPerKg = 2.20462262185;

    /// <summary>Today's plan, until the Brain makes one.</summary>
    public static readonly IReadOnlyList<Exercise> Plan =
    [
        new("back_squat", "Barbell Back Squat", "Squat Rack", 4, 5, 225 / LbPerKg, 120, "Place this phone in front and to one side, about 45°.",
            ["Brace core and sit hips back between knees.", "Keep knees tracking over toes — avoid cave-in.", "Reach hip crease below knee, then drive straight up."]),
        new("romanian_deadlift", "Romanian Deadlift", "Barbell", 3, 8, 185 / LbPerKg, 90, "Side 90° view captures hip hinge and neutral spine best.",
            ["Soft knee bend, push hips straight back.", "Keep bar close to thighs and spine neutral.", "Squeeze glutes at lockout without leaning back."], IsNew: true),
        new("pull_up", "Pull-Up", "Pull-Up Bar", 3, 8, 0, 90, "Front or rear view showing full arm extension at bottom.",
            ["Start from a controlled dead hang with shoulders active.", "Pull elbows down toward ribs until chin clears bar.", "Lower smoothly under control."]),
        new("plank", "Forearm Plank", "Floor Mat", 3, 60, 0, 60, "Low side 90° angle showing shoulders, hips, and ankles in one line.",
            ["Stack elbows directly under shoulders.", "Squeeze glutes and brace abs to prevent hip sag.", "Breathe steadily throughout the hold."]),
    ];

    /// <summary>What one press of + or − changes, in <see cref="Unit"/>.</summary>
    public double WeightStep => this.Unit == WeightUnit.Kg ? 2.5 : 5;
    public string UnitText => this.Unit == WeightUnit.Kg ? "kg" : "lb";
    public string WeightText => this.WeightKg < 0.001 ? "Bodyweight" : $"{this.ShownWeight:0.#} {this.UnitText}";

    /// <summary>To the nearest half, as on a plate.</summary>
    private double ShownWeight => Math.Round(this.WeightKg * this.UnitsPerKg * 2, MidpointRounding.AwayFromZero) / 2;
    private double UnitsPerKg => this.Unit == WeightUnit.Kg ? 1 : LbPerKg;

    /// <param name="steps">How many presses of + (or −, if negative).</param>
    public Exercise Heavier(int steps) => this with { WeightKg = Math.Max(0, this.ShownWeight + (steps * this.WeightStep)) / this.UnitsPerKg };
}
