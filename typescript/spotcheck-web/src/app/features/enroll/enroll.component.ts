import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { FormField, form, minLength, required } from '@angular/forms/signals';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { Router } from '@angular/router';
import { AccountApiService } from '../../core/account-api.service';
import { HubAdminApiService } from '../../core/hub-admin-api.service';
import { WebOidcAuthService } from '../../core/web-oidc-auth.service';

@Component({
  selector: 'app-enroll',
  standalone: true,
  imports: [
    FormField,
    MatButtonModule,
    MatCardModule,
    MatFormFieldModule,
    MatIconModule,
    MatInputModule,
  ],
  template: `
    <div class="enroll-shell">
      <mat-card appearance="outlined" class="enroll-card">
        <span class="badge">ACCESS_DENIED</span>
        <h1>Invite code required</h1>
        <p class="sub">
          Signed in as <strong>{{ identity() }}</strong>, which is not yet enrolled on this
          SpotCheck hub. Enter an invite code from a hub admin to join.
        </p>

        <form class="enroll-form" (submit)="redeem($event)">
          <mat-form-field appearance="outline" class="full-width">
            <mat-label>Invite code</mat-label>
            <input
              matInput
              [formField]="inviteForm.code"
              placeholder="XXXX-XXXX"
              autocomplete="off"
            />
          </mat-form-field>

          @if (error(); as err) {
            <p class="error-text">{{ err }}</p>
          }

          <div class="actions">
            <button mat-button type="button" (click)="signOut()">Sign out</button>
            <button
              mat-flat-button
              type="submit"
              [disabled]="submitting() || !inviteModel().code.trim()"
            >
              <mat-icon fontSet="material-symbols-outlined">vpn_key</mat-icon>
              Join hub
            </button>
          </div>
        </form>
      </mat-card>
    </div>
  `,
  styles: `
    .enroll-shell {
      display: flex;
      justify-content: center;
      align-items: center;
      min-height: calc(100vh - 52px);
      padding: 24px 16px;
    }
    .enroll-card {
      width: min(440px, 100%);
      padding: 24px;
      background: var(--surface);
      border-color: var(--border);
      display: flex;
      flex-direction: column;
      gap: 12px;
    }
    .badge {
      align-self: flex-start;
      font-size: 0.7rem;
      font-weight: 700;
      letter-spacing: 0.04em;
      padding: 2px 8px;
      border-radius: 999px;
      background: color-mix(in srgb, var(--danger) 18%, transparent);
      color: var(--danger);
    }
    h1 {
      font-size: 1.3rem;
      font-weight: 600;
    }
    .sub {
      margin: 0;
      font-size: 0.875rem;
      color: var(--muted);
    }
    .enroll-form {
      display: flex;
      flex-direction: column;
      gap: 10px;
      margin-top: 4px;
    }
    .full-width {
      width: 100%;
    }
    .error-text {
      margin: 0;
      color: var(--danger);
      font-size: 0.85rem;
    }
    .actions {
      display: flex;
      justify-content: flex-end;
      gap: 8px;
    }
  `,
})
export class EnrollComponent {
  private readonly hubApi = inject(HubAdminApiService);
  private readonly accountApi = inject(AccountApiService);
  private readonly oidc = inject(WebOidcAuthService);
  private readonly router = inject(Router);

  private readonly identity = this.oidc.oidcIdentity;
  private readonly submitting = signal<boolean>(false);
  private readonly error = signal<string | null>(null);

  private readonly inviteModel = signal({ code: '' });
  private readonly inviteForm = form(this.inviteModel, (f) => {
    required(f.code);
    minLength(f.code, 8);
  });

  private async redeem(event: Event): Promise<void> {
    event.preventDefault();
    const code = this.inviteModel().code.trim();
    if (!code) return;

    this.submitting.set(true);
    this.error.set(null);
    try {
      const profile = await this.hubApi.redeemInvite(code);
      this.accountApi.accessDenied.set(false);
      this.accountApi.currentProfile.set(profile);
      await this.router.navigateByUrl('/profile', { replaceUrl: true });
    } catch (err) {
      if (err instanceof HttpErrorResponse && err.error?.message) {
        this.error.set(String(err.error.message));
      } else {
        this.error.set('Invite code is invalid, expired, or already used.');
      }
    } finally {
      this.submitting.set(false);
    }
  }

  private async signOut(): Promise<void> {
    await this.oidc.signOut();
    this.accountApi.accessDenied.set(false);
    this.accountApi.currentProfile.set(null);
    await this.router.navigateByUrl('/login', { replaceUrl: true });
  }
}
