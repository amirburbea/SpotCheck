import { Routes } from '@angular/router';
import { authGuard } from './core/auth.guard';
import { AuthCallbackComponent } from './features/auth-callback/auth-callback.component';
import { EnrollComponent } from './features/enroll/enroll.component';
import { GymBuilderComponent } from './features/gym-builder/gym-builder.component';
import { HubAdminComponent } from './features/hub-admin/hub-admin.component';
import { ProfileGoalsComponent } from './features/profile-goals/profile-goals.component';
import { SignInComponent } from './features/sign-in/sign-in.component';

export const routes: Routes = [
  { path: '', redirectTo: 'gyms', pathMatch: 'full' },
  { path: 'login', component: SignInComponent },
  { path: 'callback', component: AuthCallbackComponent },
  { path: 'enroll', component: EnrollComponent, canActivate: [authGuard] },
  { path: 'gyms', component: GymBuilderComponent, canActivate: [authGuard] },
  { path: 'profile', component: ProfileGoalsComponent, canActivate: [authGuard] },
  { path: 'admin', component: HubAdminComponent, canActivate: [authGuard] },
  { path: '**', redirectTo: 'gyms' },
];
