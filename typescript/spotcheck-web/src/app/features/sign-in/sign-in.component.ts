import { Component, OnInit, inject } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatIconModule } from '@angular/material/icon';
import { Router } from '@angular/router';
import { WebOidcAuthService } from '../../core/web-oidc-auth.service';

@Component({
  selector: 'app-sign-in',
  standalone: true,
  imports: [MatButtonModule, MatCardModule, MatIconModule],
  template: `
    <div class="signin-shell">
      <mat-card appearance="outlined" class="signin-card">
        <img src="favicon.png" alt="" class="signin-logo" width="56" height="56" />
        <h1>SpotCheck</h1>
        <p class="signin-sub">
          Sign in to manage your gyms, equipment, and coaching profile.
        </p>

        @if (authError(); as err) {
          <p class="signin-error">{{ err }}</p>
        }

        @if (isConfigured()) {
          <button mat-flat-button type="button" class="signin-btn" (click)="signIn()">
            <mat-icon fontSet="material-symbols-outlined">login</mat-icon>
            {{ providerName() ? 'Sign in with ' + providerName() : 'Sign in' }}
          </button>
        } @else {
          <p class="signin-error">
            OIDC is not configured. Add <code>public/auth.local.json</code> to enable sign-in.
          </p>
        }
      </mat-card>
    </div>
  `,
  styles: `
    .signin-shell {
      display: flex;
      justify-content: center;
      align-items: center;
      min-height: calc(100vh - 52px);
      padding: 24px 16px;
    }
    .signin-card {
      width: min(400px, 100%);
      padding: 28px 24px;
      background: var(--surface);
      border-color: var(--border);
      display: flex;
      flex-direction: column;
      align-items: center;
      text-align: center;
      gap: 12px;
    }
    .signin-logo {
      width: 56px;
      height: 56px;
      border-radius: 14px;
    }
    h1 {
      font-size: 1.5rem;
      font-weight: 700;
    }
    .signin-sub {
      margin: 0 0 8px;
      color: var(--muted);
      font-size: 0.9rem;
    }
    .signin-btn {
      width: 100%;
      height: 44px;
    }
    .signin-error {
      margin: 0;
      color: var(--danger);
      font-size: 0.85rem;
    }
  `,
})
export class SignInComponent implements OnInit {
  private readonly oidc = inject(WebOidcAuthService);
  private readonly router = inject(Router);

  private readonly isConfigured = this.oidc.isOidcConfigured;
  private readonly providerName = this.oidc.providerName;
  private readonly authError = this.oidc.authError;

  async ngOnInit(): Promise<void> {
    await this.oidc.init();
    if (this.oidc.isSignedIn()) {
      await this.router.navigateByUrl('/gyms', { replaceUrl: true });
    }
  }

  private async signIn(): Promise<void> {
    await this.oidc.signIn();
  }
}
