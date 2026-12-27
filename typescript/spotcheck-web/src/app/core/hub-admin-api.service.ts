import { HttpClient, HttpHeaders } from '@angular/common/http';
import { Injectable, WritableSignal, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { AccountProfile, AccountRole, HubInvite, HubMember } from './account.models';
import { LocalAuthTokenService } from './auth-token.service';
import { ApiConnectionMode } from './gym-api.service';

@Injectable({ providedIn: 'root' })
export class HubAdminApiService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(LocalAuthTokenService);

  readonly mode: WritableSignal<ApiConnectionMode> = signal<ApiConnectionMode>('live');

  private readonly previewInvites: HubInvite[] = [];
  private readonly previewMembers: HubMember[] = [
    {
      accountId: '00000000-0000-0000-0000-000000000001',
      oidcSubject: 'owner-local',
      displayName: 'Hub Owner (You)',
      role: 'owner',
    },
    {
      accountId: '00000000-0000-0000-0000-000000000002',
      oidcSubject: 'partner-local',
      displayName: 'Household Member',
      role: 'user',
    },
  ];

  private headers(): HttpHeaders {
    const token = this.auth.getBearerToken();
    return token ? new HttpHeaders({ Authorization: `Bearer ${token}` }) : new HttpHeaders();
  }

  async listInvites(): Promise<HubInvite[]> {
    try {
      const result = await firstValueFrom(
        this.http.get<HubInvite[]>('/api/hub/invites', { headers: this.headers() }),
      );
      this.mode.set('live');
      return result;
    } catch {
      this.mode.set('preview');
      return structuredClone(this.previewInvites);
    }
  }

  async createInvite(expiresInHours: number): Promise<HubInvite> {
    if (this.mode() === 'live') {
      return await firstValueFrom(
        this.http.post<HubInvite>(
          '/api/hub/invites',
          { expiresInHours },
          { headers: this.headers() },
        ),
      );
    }

    const alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
    const rand = (n: number): string =>
      Array.from({ length: n }, () => alphabet[Math.floor(Math.random() * alphabet.length)]).join('');
    const now = new Date();
    const invite: HubInvite = {
      code: `${rand(4)}-${rand(4)}`,
      createdByAccountId: this.previewMembers[0].accountId,
      expiresAt: new Date(now.getTime() + expiresInHours * 3600 * 1000).toISOString(),
      redeemedByAccountId: null,
      redeemedAt: null,
      createdAt: now.toISOString(),
    };
    this.previewInvites.unshift(invite);
    return structuredClone(invite);
  }

  async redeemInvite(code: string): Promise<AccountProfile> {
    return await firstValueFrom(
      this.http.post<AccountProfile>(
        '/api/hub/invites/redeem',
        { code },
        { headers: this.headers() },
      ),
    );
  }

  async listMembers(): Promise<HubMember[]> {
    if (this.mode() === 'live') {
      try {
        return await firstValueFrom(
          this.http.get<HubMember[]>('/api/hub/members', { headers: this.headers() }),
        );
      } catch {
        this.mode.set('preview');
      }
    }

    return structuredClone(this.previewMembers);
  }

  async updateMemberRole(accountId: string, role: Exclude<AccountRole, 'owner'>): Promise<HubMember> {
    if (this.mode() === 'live') {
      return await firstValueFrom(
        this.http.patch<HubMember>(
          `/api/hub/members/${accountId}/role`,
          { role },
          { headers: this.headers() },
        ),
      );
    }

    const target = this.previewMembers.find((m) => m.accountId === accountId);
    if (!target || target.role === 'owner') {
      throw new Error('Owner role cannot be modified.');
    }
    target.role = role;
    return structuredClone(target);
  }

  async deleteMember(accountId: string): Promise<void> {
    if (this.mode() === 'live') {
      await firstValueFrom(
        this.http.delete<void>(`/api/hub/members/${accountId}`, { headers: this.headers() }),
      );
      return;
    }

    const index = this.previewMembers.findIndex((m) => m.accountId === accountId);
    if (index < 0 || this.previewMembers[index].role === 'owner') {
      throw new Error('Owner cannot be deleted.');
    }
    this.previewMembers.splice(index, 1);
  }
}
