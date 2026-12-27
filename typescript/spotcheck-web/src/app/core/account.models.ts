import { WeightUnit } from './gym.models';

export type WorkoutSplit = 'full_body' | 'upper_lower' | 'ppl' | 'circuit';
export type CoachingTone = 'concise' | 'encouraging' | 'analytical';
export type CueVerbosity = 'minimal' | 'normal' | 'detailed';
export type RestTimerStyle = 'adaptive' | 'strict' | 'relaxed';

export interface GoalWeights {
  strength: number;
  hypertrophy: number;
  cardioConditioning: number;
  fatLossRecomp: number;
  mobilityLongevity: number;
}

export interface UserPreferences {
  defaultDurationMin: number | null;
  defaultWeightUnit: WeightUnit;
  daysPerWeek: number;
  preferredSplit: WorkoutSplit;
  goals: GoalWeights;
  customGoalTarget: string;
  modalities: string[];
  coachingTone: CoachingTone;
  cueVerbosity: CueVerbosity;
  restTimerStyle: RestTimerStyle;
  mobilityTags: string[];
  squatDepthOverrideDeg: number | null;
  injuryNotes: string;
}

export type AccountRole = 'owner' | 'admin' | 'user';

export interface AccountProfile {
  accountId: string;
  oidcIdentity: string;
  preferredName: string | null;
  role: AccountRole;
  avatarUrl?: string | null;
  preferences: UserPreferences;
}

export interface HubInvite {
  code: string;
  createdByAccountId: string;
  expiresAt: string;
  redeemedByAccountId: string | null;
  redeemedAt: string | null;
  createdAt: string;
}

export interface HubMember {
  accountId: string;
  oidcSubject: string;
  displayName: string | null;
  role: AccountRole;
}

export const MODALITY_OPTIONS: readonly { id: string; label: string }[] = [
  { id: 'free_weights', label: 'Free Weights' },
  { id: 'machines_cables', label: 'Machines & Cables' },
  { id: 'bodyweight', label: 'Bodyweight' },
  { id: 'cardio_ergs', label: 'Cardio & Ergs' },
];

export const MOBILITY_TAG_OPTIONS: readonly { id: string; label: string }[] = [
  { id: 'ankle_mobility', label: 'Ankle mobility' },
  { id: 'knee_soreness', label: 'Knee soreness' },
  { id: 'lower_back', label: 'Lower back sensitivity' },
  { id: 'shoulder_sensitivity', label: 'Shoulder sensitivity' },
  { id: 'wrist_sensitivity', label: 'Wrist sensitivity' },
];

export function defaultUserPreferences(): UserPreferences {
  return {
    defaultDurationMin: 60,
    defaultWeightUnit: 'lb',
    daysPerWeek: 4,
    preferredSplit: 'full_body',
    goals: {
      strength: 4,
      hypertrophy: 4,
      cardioConditioning: 3,
      fatLossRecomp: 2,
      mobilityLongevity: 3,
    },
    customGoalTarget: '',
    modalities: ['free_weights', 'machines_cables'],
    coachingTone: 'concise',
    cueVerbosity: 'normal',
    restTimerStyle: 'adaptive',
    mobilityTags: [],
    squatDepthOverrideDeg: null,
    injuryNotes: '',
  };
}
