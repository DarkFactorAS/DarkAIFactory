const linkClass = "text-sky-700 hover:underline dark:text-sky-400";

function Link({ href, children, ...rest }) {
  return (
    <a href={href} target="_blank" rel="noopener noreferrer" className={linkClass} {...rest}>
      {children}
    </a>
  );
}

export default function TaskPullRequests({ pullRequests }) {
  if (!Array.isArray(pullRequests) || pullRequests.length === 0) return null;
  return (
    <div className="mt-4">
      <h3 className="mb-2 text-sm font-semibold uppercase tracking-wide text-slate-500 dark:text-slate-400">
        Pull requests ({pullRequests.length})
      </h3>
      <ul data-testid="task-detail-pull-requests" className="space-y-1">
        {pullRequests.map((pr, i) => (
          <li key={`${pr.repositoryName}#${pr.prNumber}-${i}`} data-testid="task-detail-pull-request"
            className="flex flex-wrap items-center gap-2 text-sm">
            {pr.repositoryUrl ? <Link href={pr.repositoryUrl}>{pr.repositoryName}</Link> : <span>{pr.repositoryName}</span>}
            {pr.prUrl ? <Link href={pr.prUrl}>#{pr.prNumber}</Link> : <span>#{pr.prNumber}</span>}
            <span className="rounded bg-slate-200 px-2 py-0.5 text-xs dark:bg-slate-700">{pr.state}</span>
            {pr.mergeCommitSha && (
              pr.commitUrl ? (
                <Link href={pr.commitUrl} data-testid="task-detail-merge-commit" title={pr.mergeCommitSha}>
                  <span className="font-mono">{pr.mergeCommitSha.slice(0, 7)}</span>
                </Link>
              ) : (
                <span data-testid="task-detail-merge-commit" title={pr.mergeCommitSha} className="font-mono">
                  {pr.mergeCommitSha.slice(0, 7)}
                </span>
              )
            )}
          </li>
        ))}
      </ul>
    </div>
  );
}
