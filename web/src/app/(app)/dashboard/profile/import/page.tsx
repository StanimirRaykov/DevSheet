import type { Metadata } from "next";
import { ImportView } from "./_components/import-view";

export const metadata: Metadata = { title: "Import from LinkedIn" };

export default function Page() {
  return <ImportView />;
}
