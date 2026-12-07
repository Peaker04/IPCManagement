import React from 'react';
import { cva, type VariantProps } from 'class-variance-authority';
import { clsx } from 'clsx';
import { twMerge } from 'tailwind-merge';
import { Loader2, RefreshCw } from 'lucide-react';
import { useDeferredSkeleton } from '../../hooks/useDeferredSkeleton';
import { resolveInteractionState } from './button-state';

export type { ComponentInteractionState } from './button-state';

const buttonVariants = cva(
  'inline-flex items-center justify-center gap-1.5 whitespace-nowrap rounded font-medium text-sm ui-control-motion duration-150 motion-safe:active:scale-[0.98] ease-out focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-slate-400 select-none cursor-pointer',
  {
    variants: {
      variant: {
        default: 'bg-slate-900 text-white hover:bg-slate-800 active:bg-slate-950 border border-transparent shadow-2xs',
        outline: 'border border-slate-300 bg-white text-slate-700 hover:bg-slate-50 hover:text-slate-900 active:bg-slate-100',
        ghost: 'text-slate-700 hover:bg-slate-100 hover:text-slate-900 active:bg-slate-200',
        destructive: 'bg-red-600 text-white hover:bg-red-700 active:bg-red-800 border border-transparent',
        link: 'text-blue-600 underline-offset-4 hover:underline p-0 h-auto font-normal',
        subtle: 'bg-slate-100 text-slate-700 hover:bg-slate-200 active:bg-slate-300',
      },
      size: {
        default: 'h-9 px-3.5 py-1.5 text-sm',
        sm: 'h-8 px-3 py-1 text-xs',
        xs: 'h-7 px-2.5 text-xs',
        icon: 'h-9 w-9 p-0',
      },
    },
    defaultVariants: {
      variant: 'default',
      size: 'default',
    },
  }
);

export interface ButtonProps
  extends React.ButtonHTMLAttributes<HTMLButtonElement>,
    VariantProps<typeof buttonVariants> {
  asChild?: boolean;
  loading?: boolean;
  loadingText?: string;
  keepContentWhileLoading?: boolean;
  active?: boolean;
}

export const Button = React.forwardRef<HTMLButtonElement, ButtonProps>(
  ({ className, variant, size, disabled, loading, loadingText, keepContentWhileLoading, active, children, onClick, ...props }, ref) => {
    const interactionState = resolveInteractionState({
      disabled,
      loading,
      active,
    });

    const isNonInteractive = interactionState === 'disabled' || interactionState === 'loading';
    const isLoading = interactionState === 'loading';
    const showSpinner = isLoading && !keepContentWhileLoading;
    const spinnerSize = size === 'xs' || size === 'sm' ? 12 : 14;

    return (
      <button
        ref={ref}
        data-interaction-state={interactionState}
        disabled={isNonInteractive}
        aria-busy={interactionState === 'loading' ? true : undefined}
        aria-disabled={interactionState === 'disabled' ? true : undefined}
        tabIndex={isNonInteractive ? -1 : props.tabIndex}
        onClick={isNonInteractive ? undefined : onClick}
        className={twMerge(
          clsx(
            buttonVariants({ variant, size }),
            // When loading or disabled, kill all hover/active pointer interactions
            isNonInteractive && 'pointer-events-none cursor-not-allowed active:scale-100',
            interactionState === 'disabled' && 'opacity-50 shadow-none',
            showSpinner && 'opacity-85 shadow-none',
            showSpinner && !loadingText && 'relative',
            interactionState === 'active' && 'ring-2 ring-slate-400 ring-offset-1',
            className
          )
        )}
        {...props}
      >
        {keepContentWhileLoading ? children : loadingText ? (
          <span className="inline-grid items-center justify-items-center">
            <span aria-hidden={isLoading || undefined} className={clsx('col-start-1 row-start-1 inline-flex items-center gap-1.5', isLoading && 'invisible')}>{children}</span>
            <span aria-hidden={!isLoading || undefined} className={clsx('col-start-1 row-start-1 inline-flex items-center gap-1.5', !isLoading && 'invisible')}>
              <Loader2 size={spinnerSize} className={clsx('shrink-0', isLoading && 'motion-safe:animate-spin')} aria-hidden="true" />
              {loadingText}
            </span>
          </span>
        ) : showSpinner ? (
          <>
            <span className="inline-flex items-center gap-1.5 opacity-0">{children}</span>
            <span className="pointer-events-none absolute inset-0 grid place-items-center" aria-hidden="true">
              <Loader2 size={spinnerSize} className="motion-safe:animate-spin" />
            </span>
          </>
        ) : children}
      </button>
    );
  }
);
Button.displayName = 'Button';

export function RefreshButton({ size, loading, disabled, onClick, ...props }: Omit<ButtonProps, 'children' | 'loadingText' | 'keepContentWhileLoading' | 'variant' | 'type'>) {
  const [acknowledging, setAcknowledging] = React.useState(false);
  const busy = Boolean(loading && !disabled);
  const showBusySpin = useDeferredSkeleton(busy);

  return <Button type="button" variant="outline" size={size} loading={loading} disabled={disabled} keepContentWhileLoading
    onClick={event => {
      setAcknowledging(true);
      onClick?.(event);
    }} {...props}>
    <RefreshCw
      size={size === 'xs' || size === 'sm' ? 12 : 14}
      className={clsx('shrink-0', acknowledging ? 'ui-refresh-turn' : showBusySpin && 'motion-safe:animate-spin',
        showBusySpin && 'motion-reduce:opacity-70')}
      onAnimationEnd={() => setAcknowledging(false)}
      aria-hidden="true"
    />
    Làm mới
  </Button>;
}
