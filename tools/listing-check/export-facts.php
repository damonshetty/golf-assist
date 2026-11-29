<?php
/**
 * Listing facts export for "Ask about this course" (DirectoryKit.Answers). Read-only.
 *
 *   wp eval-file tools/listing-check/export-facts.php <out.json>
 *
 * One record per published listing: { id, name, url, facts: [ { key, label, value, source_url, checked_on } ] }.
 * Only stored facts that came from the venue's own site, each with the URL it came from and the date it was read.
 * A fact with no official source URL or no checked date is left out (so it can never be answered).
 * Exports the club's published business phone and, when present, the official club email shown on the listing page.
 * Never exports research notes, IPs, owner details or personal (non-club) addresses.
 */
defined( 'ABSPATH' ) || exit( 1 );
$out = (string) ( $args[0] ?? '' );
if ( '' === $out ) {
	WP_CLI::error( 'Usage: wp eval-file export-facts.php <out.json>' );
}
global $wpdb;
$t    = $wpdb->prefix . 'geodir_gd_place_detail';
$rows = $wpdb->get_results( "SELECT * FROM {$t} WHERE post_status = 'publish' ORDER BY post_id", ARRAY_A ); // phpcs:ignore
$iso  = function ( $s ) { return preg_match( '/(\d{4}-\d\d-\d\d)/', (string) $s, $m ) ? $m[1] : ''; };
$money = function ( $v ) {
	if ( null === $v || '' === $v || ! is_numeric( $v ) ) {
		return '';
	}
	$f = (float) $v;
	return $f <= 0 ? 'free' : '£' . ( floor( $f ) == $f ? number_format( $f, 0 ) : number_format( $f, 2 ) );
};
$access = array(
	'visitors_welcome'   => 'Visitors welcome',
	'visitors_some_days' => 'Visitors on set days or times only',
	'pay_and_play'       => 'Pay and play: no membership needed',
	'members_only'       => 'Members and their guests only',
	'introduction'       => 'Visitors by introduction only',
);
$list = array();
foreach ( $rows as $r ) {
	$official = 'official_site' === ( $r['source_type'] ?? '' );
	$src      = (string) ( $r['source_url'] ?: $r['website'] );
	$chk      = $iso( $r['last_checked'] );
	$psrc     = (string) ( $r['prices_url'] ?: $src );
	$pchk     = $iso( $r['prices_checked'] ) ?: $chk;
	$facts    = array();
	$add      = function ( $key, $label, $value, $url = null, $date = null ) use ( &$facts, $src, $chk ) {
		$value = trim( wp_strip_all_tags( (string) $value ) );
		$url   = (string) ( $url ?? $src );
		$date  = (string) ( $date ?? $chk );
		if ( '' === $value || '' === $url || '' === $date || ! preg_match( '#^https?://#', $url ) ) {
			return;
		}
		$facts[] = array( 'key' => $key, 'label' => $label, 'value' => $value, 'source_url' => $url, 'checked_on' => $date );
	};
	if ( ! $official ) {
		continue; // nothing is answerable from a non-official source
	}
	$open = 'open' === ( $r['course_status'] ?: 'open' );
	$add( 'status', 'Status', $open ? 'Open' : ucfirst( str_replace( '_', ' ', (string) $r['course_status'] ) ) );
	if ( $open ) {
		// 0.4.7 (FSR 28 Nov, MUST 1/2 + polish): the facts say what each fee buys in plain words, in the same order and
		// with the same labels as the listing page (theme functions), never raw scraped text:
		//  - the page's "From" fee leads; when the 9-hole fee is cheaper it is the lead and the stored from fee is named by
		//    what it covers ("Visitor, 18 holes, Monday to Friday: £28");
		//  - "Standard" (not "Cheapest") when any cheaper public visitor fee exists;
		//  - an out-of-date fee (season ended, or an earlier year's list) keeps its figure with the note beside it.
		$vr    = function_exists( 'dirs_venue_row' ) ? dirs_venue_row( (int) $r['post_id'] ) : null;
		$vr    = $vr ? $vr : $r;
		$cov   = function_exists( 'dirs_fee_covers' ) ? dirs_fee_covers( $vr ) : '';
		$old   = function_exists( 'dirs_fee_old_info' ) ? dirs_fee_old_info( $vr ) : null;
		$num   = function ( $v ) { return is_numeric( $v ) ? (float) $v : null; };
		$gf    = $num( $r['green_fee_from'] );
		$g9    = $num( $r['green_fee_9'] );
		$tw    = $num( $r['green_fee_twilight'] );
		$sfx   = $old ? ' (' . $old['label'] . ')' : '';
		$fees  = array();
		if ( null !== $gf ) {
			$lead  = null === $g9 || $g9 >= $gf - 0.005;
			$cheaper = function_exists( 'dirs_has_cheaper_public_fee' ) ? dirs_has_cheaper_public_fee( $vr, $gf ) : ( null !== $tw && $tw < $gf - 0.005 );
			$flab  = $lead ? ( $cheaper ? 'Standard visitor green fee' : 'Green fee from' ) : ( '' !== $cov ? ucfirst( $cov ) : 'Visitor green fee' );
			$fees[] = array( $lead ? 0 : 1, $flab, $money( $gf ) . ( $lead && '' !== $cov ? ' (' . $cov . ')' : '' ) );
		}
		if ( null !== $g9 && ( null === $gf || abs( $g9 - $gf ) >= 0.005 ) ) {
			$fees[] = array( null !== $gf && $g9 < $gf ? 0 : 1, null !== $gf && $g9 < $gf ? 'Green fee from (9 holes)' : '9 holes', $money( $g9 ) );
		}
		foreach ( array( 'green_fee_weekday' => '18 holes, weekday', 'green_fee_weekend' => '18 holes, weekend', 'green_fee_twilight' => 'Twilight', 'green_fee_junior' => 'Junior' ) as $k => $label ) {
			$m = $money( $r[ $k ] );
			if ( '' !== $m && ! ( in_array( $k, array( 'green_fee_weekday', 'green_fee_weekend' ), true ) && null !== $gf && abs( (float) $r[ $k ] - $gf ) < 0.005 ) ) {
				$fees[] = array( 2, $label, $m );
			}
		}
		usort( $fees, function ( $a, $b ) { return $a[0] <=> $b[0]; } );
		foreach ( $fees as $f ) {
			$add( 'fee', $f[1], $f[2] . $sfx, $psrc, $pchk );
		}
		if ( $old ) {
			$add( 'fee_status', 'Price status', $old['note'], $psrc, $pchk );
		}
		$season = trim( (string) $r['price_season'] );
		$season = preg_replace( array( '/\s*\([^()]*\b(?:undated|not dated)\b[^()]*\)/i', '/,?\s*\b(?:undated|not dated)\b/i' ), '', $season );
		$season = trim( (string) $season, " ,;" );
		$undated = (bool) preg_match( '/undated|not dated/i', (string) $r['price_season'] );
		$add( 'fee_season', 'Price list', ( '' !== $season && ! preg_match( '/^current$/i', $season ) ? $season : 'Current' ) . ( $undated ? ' (the club doesn’t date this price list)' : '' ), $psrc, $pchk );
		$notes = (string) $r['price_notes'];
		if ( function_exists( 'dirs_note_safe_parts' ) ) {
			$notes = (string) dirs_note_safe_parts( $notes )[0];
		}
		if ( function_exists( 'dirs_price_notes_display' ) ) {
			$notes = dirs_price_notes_display( $vr, $notes );
		}
		$add( 'fee_details', 'Price details', $notes, $psrc, $pchk );
	}
	$add( 'access', 'Visitors', $access[ $r['access_type'] ] ?? '' );
	$add( 'visitor_times', 'Visitor times', $r['visitor_times'] );
	$add( 'visitor_rules', 'Visitor rules', $r['visitor_rules'] );
	$hc = (string) $r['handicap_certificate'];
	$add( 'handicap', 'Handicap certificate', in_array( $hc, array( 'yes', 'required' ), true ) ? 'Required' : ( in_array( $hc, array( 'no', 'not_required' ), true ) ? 'Not required' : str_replace( '_', ' ', $hc ) ) );
	$add( 'handicap', 'Handicap limit', $r['handicap_limit'] );
	$add( 'dress_code', 'Dress code', $r['dress_code'] );
	$add( 'holes', 'Holes', str_replace( ',', ' and ', (string) $r['holes'] ) );
	$add( 'par', 'Par', $r['par'] );
	$add( 'yardage', 'Length', $r['yardage'] ? $r['yardage'] . ( preg_match( '/yards/i', $r['yardage'] ) ? '' : ' yards' ) : '' );
	$hire = array_filter( array_map( 'trim', explode( ',', (string) $r['hire'] ) ) );
	$hl   = array( 'buggies' => 'buggies', 'trolleys' => 'trolleys', 'clubs' => 'clubs' );
	$add( 'hire', 'Hire', $hire ? 'For hire: ' . implode( ', ', array_map( function ( $h ) use ( $hl ) { return $hl[ $h ] ?? str_replace( '_', ' ', $h ); }, $hire ) ) : '' );
	$add( 'hire', 'Hire details', $r['hire_notes'] );
	$pr = array_filter( array_map( 'trim', explode( ',', (string) $r['practice'] ) ) );
	$add( 'practice', 'Practice', $pr ? implode( ', ', array_map( function ( $p ) { return ucfirst( str_replace( '_', ' ', $p ) ); }, $pr ) ) : '' );
	foreach ( array( 'bar_food' => 'Bar / food', 'pro_shop' => 'Pro shop', 'lessons' => 'Lessons', 'accommodation' => 'Places to stay on site', 'disabled_access' => 'Disabled access' ) as $k => $label ) {
		if ( 'yes' === ( $r[ $k ] ?? '' ) ) {
			$add( 'facilities', $label, 'Yes' );
		}
	}
	$add( 'booking', 'Book a tee time', $r['booking_url'] );
	$add( 'opening', 'Opening hours', $r['open_hours'] );
	$addr = function_exists( 'dirs_addr_join' ) ? dirs_addr_join( array( $r['street'], $r['city'], $r['county'] ?: $r['region'] ) ) : implode( ', ', array_filter( array( $r['street'], $r['city'] ) ) );
	$add( 'address', 'Address', trim( $addr . ' ' . $r['zip'] ) );
	$add( 'phone', 'Phone', $r['phone'] );
	// 0.4.12 (FSR 29 Nov): the official club email shown on the listing (Fulneck hello@fulneckgolfclub.co.uk).
	$em = strtolower( trim( (string) ( $r['email'] ?? '' ) ) );
	if ( is_email( $em ) && ! preg_match( '/@(gmail|googlemail|hotmail|outlook|live|yahoo|icloud|me)\./i', $em ) ) {
		$add( 'email', 'Email', $em );
	}
	$add( 'website', 'Website', $r['website'] );
	if ( preg_match( '#^(https?://\S+)\s*\((\d{4}-\d\d-\d\d)\)#', (string) $r['junior_source'], $js ) ) {
		$add( 'juniors', 'Juniors', $r['junior_policy'], $js[1], $js[2] );
	}
	$list[] = array( 'id' => (string) $r['post_id'], 'name' => html_entity_decode( $r['post_title'], ENT_QUOTES ), 'url' => get_permalink( (int) $r['post_id'] ), 'facts' => $facts );
}
$doc = array( 'meta' => array( 'site_name' => (string) get_option( 'blogname' ), 'generated' => gmdate( 'Y-m-d' ), 'count' => count( $list ) ), 'listings' => $list );
file_put_contents( $out, wp_json_encode( $doc, JSON_PRETTY_PRINT | JSON_UNESCAPED_SLASHES | JSON_UNESCAPED_UNICODE ) . "\n" );
WP_CLI::success( count( $list ) . " listings -> {$out}" );
