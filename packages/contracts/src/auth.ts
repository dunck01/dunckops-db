import type { ID, ISODateString } from './common';

export type CompanyStatus = 'active' | 'suspended' | 'inactive';
export type UserStatus = 'active' | 'invited' | 'disabled';
export type CompanyRole = 'owner' | 'admin' | 'operator' | 'viewer';
export type AccessScope = 'all_databases' | 'selected_databases';

export interface AuthUser {
  id: ID;
  name: string;
  email: string;
  status: UserStatus;
  createdAt: ISODateString;
  updatedAt: ISODateString;
}

export interface AuthCompany {
  id: ID;
  name: string;
  slug: string;
  status: CompanyStatus;
  coolifyUrl?: string | null;
}

export interface AuthMember {
  id: ID;
  companyId: ID;
  userId: ID;
  role: CompanyRole;
  accessScope: AccessScope;
}

export interface AuthSession {
  user: AuthUser;
  company: AuthCompany;
  member: AuthMember;
}
