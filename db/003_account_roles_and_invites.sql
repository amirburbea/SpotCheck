-- Idempotent migration: add RBAC role column to account and expiring single-use hub_invite table.
ALTER TABLE account
  ADD COLUMN IF NOT EXISTS role text NOT NULL DEFAULT 'user'
  CHECK (role IN ('owner', 'admin', 'user'));

CREATE TABLE IF NOT EXISTS hub_invite (
  code                   text PRIMARY KEY,
  created_by_account_id  uuid NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
  expires_at             timestamptz NOT NULL,
  redeemed_by_account_id uuid REFERENCES account(account_id) ON DELETE SET NULL,
  redeemed_at            timestamptz,
  created_at             timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS idx_hub_invite_expires ON hub_invite (expires_at);
