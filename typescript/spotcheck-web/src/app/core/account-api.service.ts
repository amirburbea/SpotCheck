import { HttpClient, HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { Injectable, WritableSignal, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { LocalAuthTokenService } from './auth-token.service';
import { AccountProfile, UserPreferences, defaultUserPreferences } from './account.models';
import { ApiConnectionMode } from './gym-api.service';
import { WebOidcAuthService } from './web-oidc-auth.service';

const PREVIEW_STORAGE_KEY = 'spotcheck_web_profile_preview';

@Injectable({ providedIn: 'root' })
export class AccountApiService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(LocalAuthTokenService);
  private readonly oidc = inject(WebOidcAuthService);

  readonly mode: WritableSignal<ApiConnectionMode> = signal<ApiConnectionMode>('live');
  readonly currentProfile: WritableSignal<AccountProfile | null> = signal<AccountProfile | null>(null);
  readonly accessDenied: WritableSignal<boolean> = signal<boolean>(false);

  private headers(): HttpHeaders {
    const token = this.auth.getBearerToken();
    return token ? new HttpHeaders({ Authorization: `Bearer ${token}` }) : new HttpHeaders();
  }

  async getProfile(): Promise<AccountProfile> {
    try {
      const raw = await firstValueFrom(
        this.http.get<AccountProfile>('/api/account/me', { headers: this.headers() }),
      );
      this.mode.set('live');
      this.accessDenied.set(false);
      const profile: AccountProfile = {
        ...raw,
        role: raw.role ?? 'user',
        avatarUrl: raw.avatarUrl ?? this.oidc.oidcPictureUrl(),
        preferences: this.mergeDefaults(raw.preferences),
      };
      this.currentProfile.set(profile);
      return profile;
    } catch (err) {
      if (err instanceof HttpErrorResponse && err.status === 403) {
        this.mode.set('live');
        this.accessDenied.set(true);
        this.currentProfile.set(null);
        throw err;
      }
      this.mode.set('preview');
      this.accessDenied.set(false);
      const preview = this.loadPreviewProfile();
      this.currentProfile.set(preview);
      return preview;
    }
  }

  async saveProfile(
    preferredName: string | null,
    preferences: UserPreferences,
  ): Promise<AccountProfile> {
    const cleanedName = preferredName?.trim() || null;

    if (this.mode() === 'live') {
      try {
        const updated = await firstValueFrom(
          this.http.put<AccountProfile>(
            '/api/account/me',
            { preferredName: cleanedName, preferences },
            { headers: this.headers() },
          ),
        );
        const profile: AccountProfile = {
          ...updated,
          preferences: this.mergeDefaults(updated.preferences),
        };
        this.currentProfile.set(profile);
        return profile;
      } catch {
        this.mode.set('preview');
      }
    }

    const current = this.loadPreviewProfile();
    const saved: AccountProfile = {
      ...current,
      preferredName: cleanedName,
      preferences: structuredClone(preferences),
    };
    try {
      globalThis.localStorage?.setItem(PREVIEW_STORAGE_KEY, JSON.stringify(saved));
    } catch {
      // Ignore storage restrictions
    }
    this.currentProfile.set(saved);
    return saved;
  }

  private loadPreviewProfile(): AccountProfile {
    const liveOidcIdentity = this.oidc.oidcIdentity();
    const livePicture = this.oidc.oidcPictureUrl();
    try {
      const raw = globalThis.localStorage?.getItem(PREVIEW_STORAGE_KEY);
      if (raw) {
        const parsed = JSON.parse(raw) as Partial<AccountProfile>;
        return {
          accountId: parsed.accountId ?? '00000000-0000-0000-0000-000000000001',
          oidcIdentity: liveOidcIdentity ?? parsed.oidcIdentity ?? 'athlete@example.com',
          preferredName: parsed.preferredName ?? null,
          role: parsed.role ?? 'owner',
          avatarUrl: livePicture ?? parsed.avatarUrl ?? null,
          preferences: this.mergeDefaults(parsed.preferences),
        };
      }
    } catch {
      // Ignore parse/storage errors
    }

    return {
      accountId: '00000000-0000-0000-0000-000000000001',
      oidcIdentity: liveOidcIdentity ?? 'athlete@example.com',
      preferredName: null,
      role: 'owner',
      avatarUrl: livePicture,
      preferences: defaultUserPreferences(),
    };
  }

  private mergeDefaults(partial?: Partial<UserPreferences>): UserPreferences {
    const base = defaultUserPreferences();
    if (!partial) return base;
    return {
      ...base,
      ...partial,
      goals: {
        ...base.goals,
        ...(partial.goals ?? {}),
      },
      modalities: Array.isArray(partial.modalities) ? partial.modalities : base.modalities,
      mobilityTags: Array.isArray(partial.mobilityTags) ? partial.mobilityTags : base.mobilityTags,
    };
  }
}
