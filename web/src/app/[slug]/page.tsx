import type { Metadata } from "next";
import { Suspense } from "react";
import { notFound, permanentRedirect } from "next/navigation";
import { Portfolio } from "./_components/portfolio";
import { PortfolioSkeleton } from "./_components/portfolio-skeleton";
import { isMoved, loadPortfolio } from "./load-portfolio";

export async function generateMetadata({ params }: PageProps<"/[slug]">): Promise<Metadata> {
  const data = await loadPortfolio((await params).slug);
  // Unknown or unpublished. Search engines and link previews (Slack, X, LinkedIn...) get metadata before the
  // page streams, so for them this is a real 404 status. Browsers get the page streamed: the status is already
  // 200 by then, and Next.js marks the not-found page noindex instead.
  if (!data) notFound();
  // An address the owner moved away from: send visitors (and search engines) to the current one for good (308).
  if (isMoved(data)) permanentRedirect(`/${data.movedTo}`);
  const name = data.profile?.fullName || data.displayName;
  const description = data.profile?.headline || `${name}'s projects and skills.`;
  // The preview card when the link is shared; the image comes from opengraph-image.tsx next to this page.
  return {
    title: name,
    description,
    alternates: { canonical: `/${data.slug}` },
    openGraph: { type: "profile", title: `${name} · DevSheet`, description, url: `/${data.slug}`, siteName: "DevSheet" },
    twitter: { card: "summary_large_image", title: `${name} · DevSheet`, description },
  };
}

async function PortfolioPage({ params }: { params: Promise<{ slug: string }> }) {
  const data = await loadPortfolio((await params).slug);
  if (!data) notFound();
  if (isMoved(data)) permanentRedirect(`/${data.movedTo}`);
  return <Portfolio data={data} />;
}

export default function PublicPage({ params }: PageProps<"/[slug]">) {
  return (
    <main>
      <Suspense fallback={<PortfolioSkeleton />}>
        <PortfolioPage params={params} />
      </Suspense>
    </main>
  );
}
