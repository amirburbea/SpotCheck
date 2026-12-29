import { Component, OnInit, computed, effect, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatDividerModule } from '@angular/material/divider';
import { MatIconModule } from '@angular/material/icon';
import { MatMenuModule } from '@angular/material/menu';
import { MatToolbarModule } from '@angular/material/toolbar';
import { MatTooltipModule } from '@angular/material/tooltip';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AccountApiService } from './core/account-api.service';
import { NativeBridgeService } from './core/native-bridge.service';
import { WebOidcAuthService } from './core/web-oidc-auth.service';

type ColorSchemePref = 'system' | 'light' | 'dark';

@Component({
  selector: 'app-root',
  imports: [
    MatButtonModule,
    MatDividerModule,
    MatIconModule,
    MatMenuModule,
    MatToolbarModule,
    MatTooltipModule,
    RouterLink,
    RouterLinkActive,
    RouterOutlet,
  ],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App implements OnInit {
  private readonly accountApi = inject(AccountApiService);
  private readonly oidc = inject(WebOidcAuthService);
  private readonly bridge = inject(NativeBridgeService, { optional: true });
  private readonly router = inject(Router);

  private readonly isEmbedded = this.bridge !== null;
  private readonly colorScheme = signal<ColorSchemePref>('system');
  private readonly profile = this.accountApi.currentProfile;
  private readonly isOidcConfigured = this.oidc.isOidcConfigured;
  private readonly isOidcSignedIn = this.oidc.isSignedIn;

  private readonly displayName = computed(() => {
    const p = this.profile();
    return p?.preferredName?.trim() || p?.oidcIdentity || 'Athlete';
  });

  private readonly oidcIdentity = computed(() => this.profile()?.oidcIdentity ?? '');

  private readonly avatarUrl = computed(() => this.profile()?.avatarUrl || null);

  private readonly avatarInitial = computed(() => {
    const label = this.displayName().trim();
    return label.length > 0 ? label[0].toUpperCase() : 'A';
  });

  private readonly isAdminOrOwner = computed(() => {
    const role = this.profile()?.role;
    return role === 'owner' || role === 'admin';
  });

  constructor() {
    effect(() => {
      const chosenInApp = this.bridge?.colorScheme();
      if (chosenInApp) {
        this.setColorScheme(chosenInApp);
      }
    });
  }

  async ngOnInit(): Promise<void> {
    this.restoreColorScheme();
    await this.oidc.init();
    if (this.oidc.isSignedIn()) {
      try {
        await this.accountApi.getProfile();
      } catch {
        if (this.accountApi.accessDenied()) {
          await this.router.navigateByUrl('/enroll', { replaceUrl: true });
        }
      }
    }
  }

  private async signOutOidc(): Promise<void> {
    await this.oidc.signOut();
    this.accountApi.currentProfile.set(null);
    await this.router.navigateByUrl('/login', { replaceUrl: true });
  }

  private setColorScheme(pref: ColorSchemePref): void {
    this.colorScheme.set(pref);
    document.documentElement.style.colorScheme = pref === 'system' ? 'light dark' : pref;
    try {
      globalThis.localStorage?.setItem('spotcheck_color_scheme', pref);
    } catch {
      // Ignore storage restrictions
    }
  }

  private colorSchemeIcon(): string {
    switch (this.colorScheme()) {
      case 'light':
        return 'light_mode';
      case 'dark':
        return 'dark_mode';
      default:
        return 'contrast';
    }
  }

  private colorSchemeLabel(): string {
    switch (this.colorScheme()) {
      case 'light':
        return 'Light';
      case 'dark':
        return 'Dark';
      default:
        return 'System';
    }
  }

  private restoreColorScheme(): void {
    try {
      const saved = globalThis.localStorage?.getItem('spotcheck_color_scheme');
      if (saved === 'light' || saved === 'dark' || saved === 'system') {
        this.setColorScheme(saved);
        return;
      }
    } catch {
      // Ignore storage restrictions
    }
    this.setColorScheme('system');
  }
}
