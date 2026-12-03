export function managedPresenceKind(workspace?: { type: string; role: string; status: string }) {
	if (workspace?.status !== 'Verified' || (workspace.role !== 'Owner' && workspace.role !== 'Admin')) return null;
	return workspace.type === 'Individual' || workspace.type === 'Organization' ? workspace.type : null;
}

export function canEditPrivatePresence(workspace: { id: string; type: string; role: string; status: string } | undefined, earlyAccessWorkspaceId: string | null) {
	return !!workspace && workspace.id === earlyAccessWorkspaceId && workspace.role === 'Owner'
		&& (workspace.type === 'Individual' || workspace.type === 'Organization') && (workspace.status === 'Draft' || workspace.status === 'PendingReview');
}

export type WorkLink = { label: string; url: string };

export function isWebLink(value: unknown, base?: string): value is string {
	if (typeof value !== 'string' || !value.trim()) return false;
	try {
		const url = new URL(value, base);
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

type PageSection = { type: string; heading?: string; subheading?: string; body?: string };

export function organizationPages(name: string, existing: OrganizationPageDraft[], newSite: boolean) {
	const templates = [
		{ pageType: 'Home', heading: `Welcome to ${name}`, body: 'Find a course that matches your goal, review its outline, and meet the people who teach it.' },
		{ pageType: 'About', heading: `About ${name}`, body: 'Our school brings its teaching together in one place. Read the learning goals for each course and use the instructor directory to find out who will guide you.' },
		{ pageType: 'Courses', heading: 'Course catalog', body: 'Compare learning objectives, level, and prerequisites before you enroll. Open a course below to see its curriculum.' },
		{ pageType: 'Instructors', heading: 'Meet the instructors', body: 'Get to know the teaching team behind our courses.' }
	];
	return templates.map(({ pageType, heading, body }, index) => {
		const stored = existing.find((page) => page.pageType === pageType);
		const schema: { sections: PageSection[] } = stored ? JSON.parse(stored.schemaJson) : { sections: [
			{ type: 'hero', heading }, { type: 'richText', body },
			...(pageType === 'Home' || pageType === 'Courses' ? [{ type: 'courseGrid', heading: 'Published courses' }]
				: pageType === 'Instructors' ? [{ type: 'instructorGrid', heading: 'Teaching team' }] : [])
		] };
		const page = {
			pageType, title: stored?.title ?? pageType, isVisible: stored?.isVisible ?? true,
			navigationOrder: stored?.navigationOrder ?? (existing.length ? Math.min(100, Math.max(...existing.map((p) => p.navigationOrder)) + index + 1) : index),
			included: !!stored || newSite || pageType === 'Home' || pageType === 'Courses', schema,
			hero: schema.sections.find((section) => section.type === 'hero') ?? { type: 'hero' },
			text: schema.sections.find((section) => section.type === 'richText') ?? { type: 'richText' },
			saved: ''
		};
		if (stored) page.saved = JSON.stringify(organizationPageRequest(page));
		return page;
	});
}

export function organizationPageRequest(page: Pick<OrganizationPageDraft, 'pageType' | 'title' | 'navigationOrder' | 'isVisible'> & {
	schema: { sections: PageSection[] }; hero: PageSection; text: PageSection
}): OrganizationPageDraft {
	// Edit the first hero/text in place; retain later sections, custom keys, order and existing visibility.
	const sections = [...page.schema.sections];
	if (!sections.includes(page.hero) && (page.hero.heading || page.hero.subheading)) sections.unshift(page.hero);
	if (!sections.includes(page.text) && (page.text.heading || page.text.body)) sections.splice(sections.indexOf(page.hero) + 1, 0, page.text);
	return { pageType: page.pageType, title: page.title.trim(), isVisible: page.isVisible, navigationOrder: page.navigationOrder,
		schemaJson: JSON.stringify({ ...page.schema, sections }) };
}

export type WorkspacePresence =
	| { kind: 'Educator'; profile: EducatorProfileDraft | null }
	| { kind: 'Organization'; site: OrganizationSiteDraft | null; pages: OrganizationPageDraft[] };
