export function managedPresenceKind(workspace?: { type: string; role: string; status: string }) {
	if (workspace?.status !== 'Verified' || (workspace.role !== 'Owner' && workspace.role !== 'Admin')) return null;
	return workspace.type === 'Individual' || workspace.type === 'Organization' ? workspace.type : null;
}

export type WorkLink = { label: string; url: string };

export function isWebLink(value: unknown): value is string {
	if (typeof value !== 'string') return false;
	try {
		const url = new URL(value);
		return (url.protocol === 'https:' || url.protocol === 'http:') && !url.username && !url.password;
	} catch {
		return false;
	}
}

export function workLinks(value: unknown): WorkLink[] {
	return Array.isArray(value) ? value.filter((link) => isWebLink(link?.url)).map((link) => ({
		label: typeof link.label === 'string' && link.label.trim() ? link.label : link.url,
		url: link.url
	})) : [];
}

export function profileAccent(value: unknown): string {
	return typeof value === 'string' && /^#[0-9a-f]{6}$/i.test(value) ? value : '#176B4A';
}

export interface EducatorProfileDraft {
	slug: string;
	displayName: string;
	headline: string;
	bio: string;
	photoAssetId: string | null;
	expertiseJson: string;
	linksJson: string;
	themeJson: string;
	isPublished: boolean;
}

export interface OrganizationSiteDraft {
	slug: string;
	name: string;
	logoAssetId: string | null;
	themeJson: string;
	seoJson: string;
	isPublished: boolean;
}

export interface OrganizationPageDraft {
	pageType: string;
	isVisible: boolean;
	navigationOrder: number;
	title: string;
	schemaJson: string;
}

export type WorkspacePresence =
	| { kind: 'Educator'; profile: EducatorProfileDraft | null }
	| { kind: 'Organization'; site: OrganizationSiteDraft | null; pages: OrganizationPageDraft[] };
