import { DatePipe } from '@angular/common';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormField, form } from '@angular/forms/signals';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatDividerModule } from '@angular/material/divider';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatIconModule } from '@angular/material/icon';
import { MatSelectModule } from '@angular/material/select';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatTooltipModule } from '@angular/material/tooltip';
import { AccountApiService } from '../../core/account-api.service';
import { AccountRole, HubInvite, HubMember } from '../../core/account.models';
import { HubAdminApiService } from '../../core/hub-admin-api.service';

@Component({
  selector: 'app-hub-admin',
  standalone: true,
  imports: [
    DatePipe,
    FormField,
    MatButtonModule,
    MatCardModule,
    MatDividerModule,
    MatFormFieldModule,
    MatIconModule,
    MatSelectModule,
    MatSnackBarModule,
    MatTooltipModule,
  ],
  template: `
    <div class="admin-page">
      <div class="page-header">
        <div>
          <h1>Hub Admin</h1>
          <p class="subtitle">
            Generate expiring invite codes for new lifters and manage hub roles.
          </p>
        </div>
        <span
          class="mode-pill"
          [class.live]="apiMode() === 'live'"
          [matTooltip]="apiMode() === 'live' ? 'Connected to SpotCheck.Brain (/api/hub)' : 'Brain offline — local preview mode'"
        >
          {{ apiMode() === 'live' ? 'Brain live' : 'Local preview' }}
        </span>
      </div>

      <div class="admin-grid">
        <!-- Invite Codes -->
        <mat-card appearance="outlined" class="admin-card">
          <h2 class="section-heading">Invite codes</h2>
          <p class="card-hint">
            Single-use codes expire automatically after the chosen window. New users without a
            code receive ACCESS_DENIED.
          </p>

          <form class="invite-form" (submit)="createInvite($event)">
            <mat-form-field class="expiry-field">
              <mat-label>Expires in</mat-label>
              <mat-select [formField]="inviteForm.expiresInHours">
                @for (opt of expiryOptions; track opt.hours) {
                  <mat-option [value]="opt.hours" [matTooltip]="opt.label" matTooltipPosition="right" matTooltipTouchGestures="off">
                    {{ opt.label }}
                  </mat-option>
                }
              </mat-select>
            </mat-form-field>

            <button mat-flat-button type="submit" [disabled]="creating()">
              <mat-icon fontSet="material-symbols-outlined">add_link</mat-icon>
              Generate code
            </button>
          </form>

          <mat-divider />

          <div class="list">
            @for (inv of invites(); track inv.code) {
              <div class="list-row" [class.used]="inv.redeemedAt !== null || isExpired(inv.expiresAt)">
                <div class="row-main">
                  <span class="code-text">{{ inv.code }}</span>
                  <span class="row-meta">
                    @if (inv.redeemedAt) {
                      Redeemed {{ inv.redeemedAt | date: 'short' }}
                    } @else if (isExpired(inv.expiresAt)) {
                      Expired {{ inv.expiresAt | date: 'short' }}
                    } @else {
                      Expires {{ inv.expiresAt | date: 'short' }}
                    }
                  </span>
                </div>
                @if (!inv.redeemedAt && !isExpired(inv.expiresAt)) {
                  <button
                    mat-icon-button
                    type="button"
                    matTooltip="Copy invite code"
                    aria-label="Copy invite code"
                    (click)="copyCode(inv.code)"
                  >
                    <mat-icon fontSet="material-symbols-outlined">content_copy</mat-icon>
                  </button>
                }
              </div>
            } @empty {
              <p class="empty-hint">No invite codes generated yet.</p>
            }
          </div>
        </mat-card>

        <!-- Hub Members & Roles -->
        <mat-card appearance="outlined" class="admin-card">
          <h2 class="section-heading">Hub members ({{ members().length }})</h2>
          <p class="card-hint">
            Admins can change roles and delete other members. Owners are protected and cannot be
            downgraded or deleted.
          </p>

          <div class="list">
            @for (member of members(); track member.accountId) {
              <div class="list-row">
                <div class="row-main">
                  <div class="member-top">
                    <span class="member-name">{{ member.displayName || member.oidcSubject }}</span>
                    <span class="role-badge" [class.owner]="member.role === 'owner'" [class.admin]="member.role === 'admin'">
                      {{ member.role }}
                    </span>
                  </div>
                  @if (member.displayName && member.displayName !== member.oidcSubject) {
                    <span class="row-meta">{{ member.oidcSubject }}</span>
                  }
                </div>

                <div class="row-actions">
                  @if (confirmingDelete() === member.accountId) {
                    <span class="delete-warning">Delete this member and all their workouts? This can't be undone.</span>
                    <button
                      mat-stroked-button
                      type="button"
                      [disabled]="deleting()"
                      (click)="confirmingDelete.set(null)"
                    >
                      Cancel
                    </button>
                    <button
                      mat-flat-button
                      type="button"
                      class="delete-button"
                      [disabled]="deleting()"
                      (click)="deleteMember(member)"
                    >
                      Delete
                    </button>
                  } @else if (member.role === 'owner') {
                    <span class="locked-hint" matTooltip="Owner role is protected">
                      <mat-icon fontSet="material-symbols-outlined">shield_person</mat-icon>
                    </span>
                  } @else if (member.role === 'user') {
                    <button
                      mat-stroked-button
                      type="button"
                      (click)="setRole(member, 'admin')"
                    >
                      Make admin
                    </button>
                  } @else {
                    <button
                      mat-stroked-button
                      type="button"
                      (click)="setRole(member, 'user')"
                    >
                      Set to user
                    </button>
                  }
                  @if (canDelete(member) && confirmingDelete() !== member.accountId) {
                    <button
                      mat-icon-button
                      type="button"
                      matTooltip="Delete member"
                      [attr.aria-label]="'Delete ' + (member.displayName || member.oidcSubject)"
                      (click)="confirmingDelete.set(member.accountId)"
                    >
                      <mat-icon fontSet="material-symbols-outlined">delete</mat-icon>
                    </button>
                  }
                </div>
              </div>
            }
          </div>
        </mat-card>
      </div>
    </div>
  `,
  styles: `
    .admin-page {
      max-width: 1600px;
      margin: 0 auto;
      padding: 16px 24px;
      display: flex;
      flex-direction: column;
      gap: 14px;
    }
    .page-header {
      display: flex;
      justify-content: space-between;
      align-items: flex-start;
      gap: 12px;
      flex-wrap: wrap;
    }
    .page-header h1 {
      font-size: 1.4rem;
      font-weight: 600;
    }
    .subtitle {
      margin: 4px 0 0;
      color: var(--muted);
      font-size: 0.875rem;
    }
    .mode-pill {
      font-size: 0.75rem;
      font-weight: 500;
      padding: 3px 10px;
      border-radius: 999px;
      background: var(--surface-elevated);
      border: 1px solid var(--border);
      color: var(--warn);
    }
    .mode-pill.live {
      color: var(--accent);
    }
    .admin-grid {
      display: grid;
      grid-template-columns: repeat(2, minmax(0, 1fr));
      gap: 14px;
    }
    @media (max-width: 860px) {
      .admin-grid {
        grid-template-columns: 1fr;
      }
    }
    .admin-card {
      padding: 16px;
      background: var(--surface);
      border-color: var(--border);
      display: flex;
      flex-direction: column;
      gap: 10px;
    }
    .section-heading {
      font-size: 1rem;
      font-weight: 600;
    }
    .card-hint {
      margin: -4px 0 4px;
      font-size: 0.82rem;
      color: var(--muted);
    }
    .invite-form {
      display: flex;
      align-items: center;
      gap: 10px;
      flex-wrap: wrap;
      margin-bottom: 16px;
    }
    .expiry-field {
      width: 180px;
    }
    .list {
      display: flex;
      flex-direction: column;
    }
    .list-row {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 12px;
      padding: 10px 2px;
      border-bottom: 1px solid var(--border);
    }
    .list-row:last-child {
      border-bottom: none;
    }
    .list-row.used {
      opacity: 0.55;
    }
    .row-main {
      display: flex;
      flex-direction: column;
      gap: 2px;
    }
    .code-text {
      font-family: ui-monospace, 'Cascadia Mono', monospace;
      font-size: 0.95rem;
      font-weight: 700;
      letter-spacing: 0.06em;
    }
    .member-top {
      display: flex;
      align-items: center;
      gap: 8px;
    }
    .member-name {
      font-weight: 600;
      font-size: 0.9rem;
    }
    .row-meta {
      font-size: 0.78rem;
      color: var(--muted);
    }
    .role-badge {
      font-size: 0.7rem;
      font-weight: 600;
      padding: 2px 8px;
      border-radius: 999px;
      background: var(--surface-elevated);
      border: 1px solid var(--border);
      color: var(--muted);
      text-transform: capitalize;
    }
    .role-badge.owner {
      color: var(--accent);
      border-color: color-mix(in srgb, var(--accent) 50%, var(--border));
    }
    .role-badge.admin {
      color: var(--warn);
      border-color: color-mix(in srgb, var(--warn) 50%, var(--border));
    }
    .row-actions {
      display: flex;
      align-items: center;
      justify-content: flex-end;
      flex-wrap: wrap;
      gap: 8px;
    }
    .delete-warning {
      font-size: 0.82rem;
      color: var(--danger);
    }
    .delete-button {
      --mat-button-filled-container-color: var(--danger);
    }
    .locked-hint {
      color: var(--muted);
      display: inline-flex;
      padding: 0 8px;
    }
    .empty-hint {
      margin: 10px 0 4px;
      font-size: 0.85rem;
      color: var(--muted);
    }
  `,
})
export class HubAdminComponent implements OnInit {
  private readonly api = inject(HubAdminApiService);
  private readonly accountApi = inject(AccountApiService);
  private readonly snackBar = inject(MatSnackBar);

  private readonly apiMode = this.api.mode;
  private readonly invites = signal<HubInvite[]>([]);
  private readonly members = signal<HubMember[]>([]);
  private readonly creating = signal<boolean>(false);
  private readonly confirmingDelete = signal<string | null>(null);
  private readonly deleting = signal<boolean>(false);

  private readonly expiryOptions = [
    { hours: 6, label: '6 hours' },
    { hours: 24, label: '24 hours' },
    { hours: 72, label: '3 days' },
    { hours: 168, label: '7 days' },
  ] as const;

  private readonly inviteModel = signal({ expiresInHours: 24 });
  private readonly inviteForm = form(this.inviteModel);

  async ngOnInit(): Promise<void> {
    const [invites, members] = await Promise.all([this.api.listInvites(), this.api.listMembers()]);
    this.invites.set(invites);
    this.members.set(members);
  }

  private async createInvite(event: Event): Promise<void> {
    event.preventDefault();
    this.creating.set(true);
    try {
      const created = await this.api.createInvite(Number(this.inviteModel().expiresInHours) || 24);
      this.invites.update((list) => [created, ...list]);
      await this.copyCode(created.code);
    } catch {
      this.snackBar.open('Could not create invite code. Check connection or permissions.', 'Dismiss', {
        duration: 4000,
      });
    } finally {
      this.creating.set(false);
    }
  }

  private async copyCode(code: string): Promise<void> {
    try {
      await navigator.clipboard?.writeText(code);
      this.snackBar.open(`Copied invite code ${code}`, 'Dismiss', { duration: 2500 });
    } catch {
      this.snackBar.open(`Invite code: ${code}`, 'Dismiss', { duration: 3500 });
    }
  }

  private async setRole(member: HubMember, role: Exclude<AccountRole, 'owner'>): Promise<void> {
    try {
      const updated = await this.api.updateMemberRole(member.accountId, role);
      this.members.update((list) =>
        list.map((m) => (m.accountId === member.accountId ? updated : m)),
      );
      this.snackBar.open(
        `${updated.displayName || updated.oidcSubject} is now ${updated.role}`,
        'Dismiss',
        { duration: 2500 },
      );
    } catch {
      this.snackBar.open('Could not update member role. Check connection or permissions.', 'Dismiss', {
        duration: 4000,
      });
    }
  }

  private canDelete(member: HubMember): boolean {
    return member.role !== 'owner' && member.accountId !== this.accountApi.currentProfile()?.accountId;
  }

  private async deleteMember(member: HubMember): Promise<void> {
    this.deleting.set(true);
    try {
      await this.api.deleteMember(member.accountId);
      this.members.update((list) => list.filter((m) => m.accountId !== member.accountId));
      this.snackBar.open(`Deleted ${member.displayName || member.oidcSubject}`, 'Dismiss', {
        duration: 2500,
      });
    } catch {
      this.snackBar.open('Could not delete member. Check connection or permissions.', 'Dismiss', {
        duration: 4000,
      });
    } finally {
      this.deleting.set(false);
      this.confirmingDelete.set(null);
    }
  }

  private isExpired(iso: string): boolean {
    return Date.parse(iso) <= Date.now();
  }
}
