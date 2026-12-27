import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormField, form, max, min } from '@angular/forms/signals';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatChipSelectionChange, MatChipsModule } from '@angular/material/chips';
import { MatDividerModule } from '@angular/material/divider';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatTooltipModule } from '@angular/material/tooltip';
import { AccountApiService } from '../../core/account-api.service';
import { WebOidcAuthService } from '../../core/web-oidc-auth.service';
import {
  CoachingTone,
  CueVerbosity,
  MOBILITY_TAG_OPTIONS,
  MODALITY_OPTIONS,
  RestTimerStyle,
  UserPreferences,
  WorkoutSplit,
  defaultUserPreferences,
} from '../../core/account.models';
import { WeightUnit } from '../../core/gym.models';

interface ProfileFormModel {
  preferredName: string;
  defaultDurationMin: number | null;
  defaultWeightUnit: WeightUnit;
  daysPerWeek: number;
  preferredSplit: WorkoutSplit;
  strength: number;
  hypertrophy: number;
  cardioConditioning: number;
  fatLossRecomp: number;
  mobilityLongevity: number;
  customGoalTarget: string;
  coachingTone: CoachingTone;
  cueVerbosity: CueVerbosity;
  restTimerStyle: RestTimerStyle;
  squatDepthOverrideDeg: number | null;
  injuryNotes: string;
}

@Component({
  selector: 'app-profile-goals',
  standalone: true,
  imports: [
    FormField,
    MatButtonModule,
    MatCardModule,
    MatChipsModule,
    MatDividerModule,
    MatFormFieldModule,
    MatIconModule,
    MatInputModule,
    MatSelectModule,
    MatSnackBarModule,
    MatTooltipModule,
  ],
  templateUrl: './profile-goals.component.html',
  styleUrl: './profile-goals.component.css',
})
export class ProfileGoalsComponent implements OnInit {
  private readonly api = inject(AccountApiService);
  private readonly oidc = inject(WebOidcAuthService);
  private readonly snackBar = inject(MatSnackBar);

  private readonly apiMode = this.api.mode;
  private readonly modalityOptions = MODALITY_OPTIONS;
  private readonly mobilityOptions = MOBILITY_TAG_OPTIONS;

  private readonly oidcIdentity = computed<string>(
    () => this.api.currentProfile()?.oidcIdentity ?? this.oidc.oidcIdentity() ?? '',
  );
  private readonly modalities = signal<string[]>(defaultUserPreferences().modalities);
  private readonly mobilityTags = signal<string[]>(defaultUserPreferences().mobilityTags);
  private readonly saving = signal<boolean>(false);

  private readonly profileModel = signal<ProfileFormModel>(
    this.toFormModel('', defaultUserPreferences()),
  );
  private readonly profileForm = form(this.profileModel, (f) => {
    min(f.daysPerWeek, 1);
    max(f.daysPerWeek, 7);
    min(f.strength, 1);
    max(f.strength, 5);
    min(f.hypertrophy, 1);
    max(f.hypertrophy, 5);
    min(f.cardioConditioning, 1);
    max(f.cardioConditioning, 5);
    min(f.fatLossRecomp, 1);
    max(f.fatLossRecomp, 5);
    min(f.mobilityLongevity, 1);
    max(f.mobilityLongevity, 5);
  });

  private readonly durationOptions: readonly { value: number | null; label: string }[] = [
    { value: 30, label: '30 min' },
    { value: 45, label: '45 min' },
    { value: 60, label: '60 min' },
    { value: 90, label: '90 min' },
    { value: 120, label: '2 hours' },
    { value: null, label: 'Open (no timer pressure)' },
  ];

  private readonly splitOptions: readonly { value: WorkoutSplit; label: string }[] = [
    { value: 'full_body', label: 'Full Body' },
    { value: 'upper_lower', label: 'Upper / Lower' },
    { value: 'ppl', label: 'Push / Pull / Legs' },
    { value: 'circuit', label: 'Circuit / Conditioning' },
  ];

  private readonly toneOptions: readonly { value: CoachingTone; label: string }[] = [
    { value: 'concise', label: 'Concise (short cues only)' },
    { value: 'encouraging', label: 'Encouraging (supportive coach)' },
    { value: 'analytical', label: 'Analytical (metrics & tempo)' },
  ];

  private readonly verbosityOptions: readonly { value: CueVerbosity; label: string }[] = [
    { value: 'minimal', label: 'Minimal' },
    { value: 'normal', label: 'Normal' },
    { value: 'detailed', label: 'Detailed' },
  ];

  private readonly restStyleOptions: readonly { value: RestTimerStyle; label: string }[] = [
    { value: 'adaptive', label: 'Adaptive (Coach-led)' },
    { value: 'strict', label: 'Strict countdown' },
    { value: 'relaxed', label: 'Relaxed (no reminders)' },
  ];

  async ngOnInit(): Promise<void> {
    const profile = await this.api.getProfile();
    this.modalities.set(profile.preferences.modalities);
    this.mobilityTags.set(profile.preferences.mobilityTags);
    this.profileModel.set(this.toFormModel(profile.preferredName ?? '', profile.preferences));
  }

  private onChipToggle(
    list: 'modalities' | 'mobilityTags',
    id: string,
    event: MatChipSelectionChange,
  ): void {
    if (!event.isUserInput) return;
    const target = list === 'modalities' ? this.modalities : this.mobilityTags;
    target.update((cur) => {
      if (event.selected) {
        return cur.includes(id) ? cur : [...cur, id];
      }
      return cur.filter((x) => x !== id);
    });
  }

  private hasValue(list: 'modalities' | 'mobilityTags', id: string): boolean {
    return (list === 'modalities' ? this.modalities() : this.mobilityTags()).includes(id);
  }

  private async save(): Promise<void> {
    this.saving.set(true);
    try {
      const m = this.profileModel();
      const prefs: UserPreferences = {
        defaultDurationMin: m.defaultDurationMin,
        defaultWeightUnit: m.defaultWeightUnit,
        daysPerWeek: Math.min(7, Math.max(1, Number(m.daysPerWeek) || 4)),
        preferredSplit: m.preferredSplit,
        goals: {
          strength: Number(m.strength) || 1,
          hypertrophy: Number(m.hypertrophy) || 1,
          cardioConditioning: Number(m.cardioConditioning) || 1,
          fatLossRecomp: Number(m.fatLossRecomp) || 1,
          mobilityLongevity: Number(m.mobilityLongevity) || 1,
        },
        customGoalTarget: m.customGoalTarget,
        modalities: this.modalities(),
        coachingTone: m.coachingTone,
        cueVerbosity: m.cueVerbosity,
        restTimerStyle: m.restTimerStyle,
        mobilityTags: this.mobilityTags(),
        squatDepthOverrideDeg: m.squatDepthOverrideDeg,
        injuryNotes: m.injuryNotes,
      };
      const saved = await this.api.saveProfile(m.preferredName, prefs);
      this.profileModel.set(this.toFormModel(saved.preferredName ?? '', saved.preferences));
      const display = saved.preferredName || saved.oidcIdentity;
      this.snackBar.open(`Saved profile for ${display}`, 'Dismiss', { duration: 2500 });
    } catch {
      this.snackBar.open('Could not save profile. Check connection or sign in again.', 'Dismiss', {
        duration: 4000,
      });
    } finally {
      this.saving.set(false);
    }
  }

  private toFormModel(preferredName: string, p: UserPreferences): ProfileFormModel {
    return {
      preferredName,
      defaultDurationMin: p.defaultDurationMin,
      defaultWeightUnit: p.defaultWeightUnit,
      daysPerWeek: p.daysPerWeek,
      preferredSplit: p.preferredSplit,
      strength: p.goals.strength,
      hypertrophy: p.goals.hypertrophy,
      cardioConditioning: p.goals.cardioConditioning,
      fatLossRecomp: p.goals.fatLossRecomp,
      mobilityLongevity: p.goals.mobilityLongevity,
      customGoalTarget: p.customGoalTarget,
      coachingTone: p.coachingTone,
      cueVerbosity: p.cueVerbosity,
      restTimerStyle: p.restTimerStyle,
      squatDepthOverrideDeg: p.squatDepthOverrideDeg,
      injuryNotes: p.injuryNotes,
    };
  }
}
